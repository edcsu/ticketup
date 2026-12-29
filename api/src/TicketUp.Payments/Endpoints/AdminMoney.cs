using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Organizers.Contracts;
using TicketUp.Payments.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Payments.Endpoints;

public sealed record OrganizerBalance(Guid OrganizerId, string OrganizerName, List<Balance> Balances);
public sealed record PayoutRequest(string Currency, long Amount, string Reference, string? Note);
public sealed record PaidByHandRequest(string Reference);
public sealed record RefundItem(
    Guid Id, Guid OrderId, string? OrderReference, string? BuyerName, string? BuyerEmail, string Provider, string? Phone, long Amount, string Currency, string Reason,
    RefundStatus Status, int Attempts, string? Problem, string? PaidByHandReference, DateTime CreatedAtUtc, DateTime? DoneAtUtc);
public sealed record PaymentItem(
    Guid Id, Guid OrderId, string Provider, string Method, PaymentStatus Status, long Amount, string Currency, string? ProviderReference, string? Problem, DateTime CreatedAtUtc);

internal sealed record RecordPayoutCommand(Guid OrganizerId, PayoutRequest Payout) : IRequest<Result<Guid>>;

internal sealed class RecordPayoutValidator : AbstractValidator<RecordPayoutCommand>
{
    public RecordPayoutValidator() => RuleFor(x => x.Payout).ChildRules(p =>
    {
        p.RuleFor(x => x.Currency).Must(Money.IsSupported).WithMessage("Pick a supported currency.");
        p.RuleFor(x => x.Amount).GreaterThan(0);
        p.RuleFor(x => x.Reference).NotEmpty().MaximumLength(100);
        p.RuleFor(x => x.Note).MaximumLength(500);
    }).OverridePropertyName("");
}

internal sealed class RecordPayoutHandler(PaymentsDbContext db, LedgerBook book, TimeProvider clock) : IRequestHandler<RecordPayoutCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(RecordPayoutCommand request, CancellationToken ct)
    {
        var (currency, amount) = (request.Payout.Currency, request.Payout.Amount);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Two admins clicking at once take turns here, so the second one sees the first payout.
        await db.LockAsync(request.OrganizerId, ct);
        var balance = (await book.BalancesAsync(request.OrganizerId, ct)).GetValueOrDefault(request.OrganizerId)?.FirstOrDefault(b => b.Currency == currency);
        if (balance is null || amount > balance.Payable)
            return Result.Conflict($"Only {Money.Format(Math.Max(balance?.Payable ?? 0, 0), currency)} can be paid out right now.");

        var payout = new Payout { OrganizerId = request.OrganizerId, Currency = currency, Amount = amount, Reference = request.Payout.Reference.Trim(), Note = request.Payout.Note?.Trim() };
        payout.Raise(new PayoutRecorded(request.OrganizerId, currency, amount, payout.Reference));
        db.Payouts.Add(payout);
        db.Ledger.Add(new LedgerEntry
        {
            OrganizerId = request.OrganizerId, Currency = currency, Kind = LedgerKind.Payout, Amount = -amount, Reference = $"{LedgerKind.Payout}:{payout.Id}", AtUtc = clock.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return payout.Id;
    }
}

/// <param name="PaidReference">Set when the money was sent by hand. Empty to try the provider again.</param>
internal sealed record ResolveRefundCommand(Guid RefundId, string? PaidReference) : IRequest<Result>;

internal sealed class ResolveRefundHandler(PaymentsDbContext db, TimeProvider clock) : IRequestHandler<ResolveRefundCommand, Result>
{
    public async Task<Result> Handle(ResolveRefundCommand request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var refund = await db.Refunds.FromSql($"select * from payments.refunds where id = {request.RefundId} for update").SingleOrDefaultAsync(ct);
        if (refund is null) return Result.NotFound();
        // While it's still being tried, paying by hand could send the money twice.
        if (refund.Status != RefundStatus.NeedsAttention) return Result.Conflict("This refund doesn't need help.");

        var now = clock.GetUtcNow().UtcDateTime;
        if (request.PaidReference is { } reference)
        {
            refund.PaidByHandReference = reference.Trim();
            refund.Finish(now);
        }
        else
        {
            refund.Status = RefundStatus.Pending;
            refund.Attempts = 0;
            refund.NextAttemptAtUtc = now;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }
}

internal sealed class AdminMoney : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/admin").RequireAuthorization(Policies.Admin).WithTags("Admin");

        group.MapGet("/balances", async (LedgerBook book, ISender sender, CancellationToken ct) =>
            {
                var balances = await book.BalancesAsync(null, ct);
                var organizers = await sender.Send(new GetOrganizersQuery([.. balances.Keys]), ct);
                return Results.Ok(balances.Select(b => new OrganizerBalance(b.Key, organizers.GetValueOrDefault(b.Key)?.Name ?? "", b.Value)).OrderBy(b => b.OrganizerName).ToList());
            })
            .Returns<List<OrganizerBalance>>().WithName("ListBalances").WithSummary("What every organizer is owed");

        group.MapPost("/organizers/{organizerId:guid}/payouts", async (Guid organizerId, PayoutRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new RecordPayoutCommand(organizerId, body), ct)).ToApiResult())
            .Returns<Guid>().ProducesProblem(409).WithName("RecordPayout").WithSummary("Record money you sent to an organizer");

        group.MapGet("/payouts", async (int? page, int? pageSize, PaymentsDbContext db, ISender sender, CancellationToken ct) =>
            {
                var result = await db.Payouts.AsNoTracking().OrderByDescending(p => p.CreatedAtUtc).ToPagedAsync(page, pageSize, ct);
                var organizers = await sender.Send(new GetOrganizersQuery([.. result.Items.Select(p => p.OrganizerId).Distinct()]), ct);
                return Results.Ok(new PagedList<PayoutItem>([.. result.Items.Select(p => new PayoutItem(p.Id, p.OrganizerId, organizers.GetValueOrDefault(p.OrganizerId)?.Name,
                    p.Currency, p.Amount, p.Reference, p.Note, p.CreatedAtUtc))], result.Page, result.PageSize, result.Total));
            })
            .Returns<PagedList<PayoutItem>>().WithName("ListAllPayouts").WithSummary("Every payout");

        group.MapGet("/refunds", async (RefundStatus? status, int? page, int? pageSize, PaymentsDbContext db, ISender sender, CancellationToken ct) =>
            {
                var query = from r in db.Refunds.AsNoTracking()
                            join p in db.Payments on r.PaymentId equals p.Id
                            where status == null || r.Status == status
                            orderby r.CreatedAtUtc descending, r.Id
                            select new { r, p.Provider, p.Phone };
                var result = await query.ToPagedAsync(page, pageSize, ct);
                var buyers = await sender.Send(new GetOrderBuyersQuery([.. result.Items.Select(x => x.r.OrderId).Distinct()]), ct);
                return Results.Ok(new PagedList<RefundItem>([.. result.Items.Select(x =>
                {
                    var buyer = buyers.GetValueOrDefault(x.r.OrderId);
                    return new RefundItem(x.r.Id, x.r.OrderId, buyer?.Reference, buyer?.Name, buyer?.Email, x.Provider, x.Phone, x.r.Amount, x.r.Currency, x.r.Reason,
                        x.r.Status, x.r.Attempts, x.r.Problem, x.r.PaidByHandReference, x.r.CreatedAtUtc, x.r.DoneAtUtc);
                })], result.Page, result.PageSize, result.Total));
            })
            .Returns<PagedList<RefundItem>>().WithName("ListRefunds").WithSummary("Refunds. Filter by NeedsAttention to see stuck ones");

        group.MapPost("/refunds/{refundId:guid}/retry", async (Guid refundId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ResolveRefundCommand(refundId, null), ct)).ToApiResult())
            .ReturnsNothing().ProducesProblem(409).WithName("RetryRefund").WithSummary("Try a stuck refund again");

        group.MapPost("/refunds/{refundId:guid}/paid-by-hand", async (Guid refundId, PaidByHandRequest body, ISender sender, CancellationToken ct) =>
                (string.IsNullOrWhiteSpace(body.Reference) || body.Reference.Length > 100
                    ? Result.Invalid(ResultMapping.Error("reference", "Add the reference of the payment you made, up to 100 letters."))
                    : await sender.Send(new ResolveRefundCommand(refundId, body.Reference), ct)).ToApiResult())
            .ReturnsNothing().ProducesProblem(409).WithName("RefundPaidByHand").WithSummary("Mark a stuck refund as paid outside the app");

        group.MapGet("/payments", async (PaymentStatus? status, int? page, int? pageSize, PaymentsDbContext db, CancellationToken ct) =>
                Results.Ok(await db.Payments.AsNoTracking().Where(p => status == null || p.Status == status).OrderByDescending(p => p.CreatedAtUtc).ThenBy(p => p.Id)
                    .Select(p => new PaymentItem(p.Id, p.OrderId, p.Provider, p.Method, p.Status, p.Amount, p.Currency, p.ProviderReference, p.Problem, p.CreatedAtUtc)).ToPagedAsync(page, pageSize, ct)))
            .Returns<PagedList<PaymentItem>>().WithName("ListPayments").WithSummary("Payments. Filter by NeedsReview to see wrong amounts");
    }
}
