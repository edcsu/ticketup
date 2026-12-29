using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.Exports;
using TicketUp.Organizers.Contracts;
using TicketUp.Payments.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Audit;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Payments.Endpoints;

public sealed record LedgerItem(Guid Id, DateTime AtUtc, LedgerKind Kind, Guid? EventId, Guid? OrderId, long Amount, string Currency, string Reference);
public sealed record PayoutItem(Guid Id, Guid OrganizerId, string? OrganizerName, string Currency, long Amount, string Reference, string? Note, DateTime CreatedAtUtc);

/// <param name="AccountNumber">Only owners and site admins see all of it.</param>
public sealed record PayoutDetailsResponse(PayoutMethod Method, string Institution, string AccountName, string AccountNumber, DateTime ChangedAtUtc);
public sealed record PayoutDetailsRequest(PayoutMethod Method, string Institution, string AccountName, string AccountNumber);

internal sealed record SavePayoutDetailsCommand(Guid OrganizerId, PayoutDetailsRequest Details) : IRequest<Result>;

internal sealed class SavePayoutDetailsValidator : AbstractValidator<SavePayoutDetailsCommand>
{
    public SavePayoutDetailsValidator() => RuleFor(x => x.Details).ChildRules(d =>
    {
        d.RuleFor(x => x.Method).IsInEnum();
        d.RuleFor(x => x.Institution).NotEmpty().MaximumLength(100);
        d.RuleFor(x => x.AccountName).NotEmpty().MaximumLength(100);
        d.RuleFor(x => x.AccountNumber).NotEmpty().MaximumLength(50);
    }).OverridePropertyName("");
}

internal sealed class SavePayoutDetailsHandler(PaymentsDbContext db, IOrganizerAccess access, ICurrentUser user) : IRequestHandler<SavePayoutDetailsCommand, Result>
{
    public async Task<Result> Handle(SavePayoutDetailsCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.OrganizerId, Permission.EditPayoutDetails, ct: ct);
        if (!allowed.IsSuccess) return allowed;

        var details = await db.PayoutDetails.FirstOrDefaultAsync(d => d.OrganizerId == request.OrganizerId, ct);
        if (details is null)
        {
            details = new PayoutDetails { OrganizerId = request.OrganizerId, Institution = "", AccountName = "", AccountNumber = "" };
            db.PayoutDetails.Add(details);
        }
        details.Method = request.Details.Method;
        details.Institution = request.Details.Institution.Trim();
        details.AccountName = request.Details.AccountName.Trim();
        details.AccountNumber = request.Details.AccountNumber.Trim();
        // All owners get an email. Changing where money goes is a common fraud trick.
        details.Raise(new PayoutDetailsChanged(request.OrganizerId, user.RequiredId));
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed class OrganizerMoney : IEndpoint
{
    private sealed record LedgerRow(LedgerEntry Entry, string? EventName);

    private static readonly ExportTable<LedgerRow> LedgerTable = new("balance", "Balance history",
    [
        new("Date", r => r.Entry.AtUtc, 1.2), new("Type", r => r.Entry.Kind == LedgerKind.FeeReturned ? "Fee returned" : r.Entry.Kind),
        new("Event", r => r.EventName, 2), new("Amount", r => Money.ToMajor(r.Entry.Amount, r.Entry.Currency)), new("Currency", r => r.Entry.Currency, 0.8)
    ]);

    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/organizers/{organizerId:guid}").RequireAuthorization().WithTags("Money");

        group.MapGet("/balance", async (Guid organizerId, IOrganizerAccess access, LedgerBook book, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(organizerId, Permission.ViewMoney, ct: ct);
                return allowed.IsSuccess ? Results.Ok((await book.BalancesAsync(organizerId, ct)).GetValueOrDefault(organizerId) ?? []) : allowed.ToApiResult();
            })
            .Returns<List<Balance>>().WithName("GetBalance").WithSummary("What you are owed, per currency");

        group.MapGet("/ledger", async (Guid organizerId, int? page, int? pageSize, IOrganizerAccess access, PaymentsDbContext db, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(organizerId, Permission.ViewMoney, ct: ct);
                if (!allowed.IsSuccess) return allowed.ToApiResult();
                return Results.Ok(await db.Ledger.AsNoTracking().Where(l => l.OrganizerId == organizerId).OrderByDescending(l => l.AtUtc).ThenByDescending(l => l.Id)
                    .Select(l => new LedgerItem(l.Id, l.AtUtc, l.Kind, l.EventId, l.OrderId, l.Amount, l.Currency, l.Reference)).ToPagedAsync(page, pageSize, ct));
            })
            .Returns<PagedList<LedgerItem>>().WithName("ListLedger").WithSummary("Every sale, fee, refund and payout");

        group.MapGet("/ledger/export", async (Guid organizerId, string? format, IOrganizerAccess access, PaymentsDbContext db, Exporter exporter, ISender sender, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(organizerId, Permission.ViewMoney, ct: ct);
                if (!allowed.IsSuccess) return allowed.ToApiResult();
                var rows = db.Ledger.AsNoTracking().Where(l => l.OrganizerId == organizerId).OrderByDescending(l => l.AtUtc).ThenByDescending(l => l.Id);
                var eventIds = await rows.Where(l => l.EventId != null).Select(l => l.EventId!.Value).Distinct().ToListAsync(ct);
                var events = await sender.Send(new GetEventsQuery(eventIds), ct);
                return await exporter.CreateAsync(format, LedgerTable,
                    rows.AsAsyncEnumerable().Select(l => new LedgerRow(l, l.EventId is { } id ? events.GetValueOrDefault(id)?.Name : null)), organizerId.ToString(), ct);
            })
            .IsExport().WithName("ExportLedger").WithSummary("Download the balance history");

        group.MapGet("/payouts", async (Guid organizerId, int? page, int? pageSize, IOrganizerAccess access, PaymentsDbContext db, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(organizerId, Permission.ViewMoney, ct: ct);
                if (!allowed.IsSuccess) return allowed.ToApiResult();
                return Results.Ok(await db.Payouts.AsNoTracking().Where(p => p.OrganizerId == organizerId).OrderByDescending(p => p.CreatedAtUtc)
                    .Select(p => new PayoutItem(p.Id, p.OrganizerId, null, p.Currency, p.Amount, p.Reference, p.Note, p.CreatedAtUtc)).ToPagedAsync(page, pageSize, ct));
            })
            .Returns<PagedList<PayoutItem>>().WithName("ListPayouts").WithSummary("Money already sent to you");

        group.MapGet("/payout-details", async (Guid organizerId, IOrganizerAccess access, ICurrentUser user, PaymentsDbContext db, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(organizerId, Permission.ViewMoney, ct: ct);
                if (!allowed.IsSuccess) return allowed.ToApiResult();
                var details = await db.PayoutDetails.AsNoTracking().FirstOrDefaultAsync(d => d.OrganizerId == organizerId, ct);
                if (details is null) return Results.NoContent();
                var full = user.IsAdmin || (await access.RequireAsync(organizerId, Permission.EditPayoutDetails, ct: ct)).IsSuccess;
                return Results.Ok(new PayoutDetailsResponse(details.Method, details.Institution, details.AccountName,
                    full ? details.AccountNumber : AuditInterceptor.Mask(details.AccountNumber)!, details.UpdatedAtUtc ?? details.CreatedAtUtc));
            })
            .Returns<PayoutDetailsResponse>().Produces(204).WithName("GetPayoutDetails").WithSummary("Where payouts are sent");

        group.MapPut("/payout-details", async (Guid organizerId, PayoutDetailsRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new SavePayoutDetailsCommand(organizerId, body), ct)).ToApiResult())
            .ReturnsNothing().WithName("SavePayoutDetails").WithSummary("Change where payouts are sent. Every owner gets an email");
    }
}
