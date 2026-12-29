using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TicketUp.Payments.Providers;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Payments.Endpoints;

public sealed record MethodResponse(string Id, string Label, CheckoutKind Kind);

/// <param name="RedirectUrl">Send the buyer here. For phone payments it's empty, except the test provider links to its pretend phone.</param>
public sealed record PaymentResponse(Guid Id, string Method, string Label, CheckoutKind Kind, PaymentStatus Status, long Amount, string Currency, string? RedirectUrl, string? Problem);
public sealed record OrderPaymentResponse(List<MethodResponse> Methods, PaymentResponse? Payment);
public sealed record PayRequest(string Method, string? Phone);

internal sealed class PaymentMethods(ProviderList providers, FeatureChecker features)
{
    /// <summary>Ways to pay this amount that are set up and switched on.</summary>
    public async Task<List<(IPaymentProvider Provider, PaymentMethod Method)>> ForAsync(long amount, string currency, CancellationToken ct)
    {
        List<(IPaymentProvider, PaymentMethod)> found = [];
        foreach (var provider in providers.All)
        {
            if (provider.Name != MockProvider.ProviderName && !await features.IsOnAsync(Features.PaymentProvider(provider.Name), ct)) continue;
            found.AddRange(provider.Methods
                .Where(m => m.Currencies.Contains(currency) && (!m.WholeAmountsOnly || decimal.IsInteger(Money.ToMajor(amount, currency))))
                .Select(m => (provider, m)));
        }
        return found;
    }

    public PaymentResponse Show(Payment p)
    {
        var method = providers.All.SelectMany(x => x.Methods).FirstOrDefault(m => m.Id == p.Method);
        return new PaymentResponse(p.Id, p.Method, method?.Label ?? p.Provider, method?.Kind ?? CheckoutKind.Redirect, p.Status, p.Amount, p.Currency,
            p.Status == PaymentStatus.Pending ? p.RedirectUrl : null, p.Problem);
    }
}

internal sealed record GetOrderPaymentQuery(Guid OrderId, Guid UserId) : IRequest<Result<OrderPaymentResponse>>;

internal sealed class GetOrderPaymentHandler(PaymentsDbContext db, PaymentMethods methods, ISender sender) : IRequestHandler<GetOrderPaymentQuery, Result<OrderPaymentResponse>>
{
    public async Task<Result<OrderPaymentResponse>> Handle(GetOrderPaymentQuery request, CancellationToken ct)
    {
        var order = await sender.Send(new GetCheckoutOrderQuery(request.OrderId, request.UserId), ct);
        if (order is null) return Result.NotFound();
        var available = await methods.ForAsync(order.Total, order.Currency, ct);
        var latest = await db.Payments.AsNoTracking().Where(p => p.OrderId == order.OrderId).OrderByDescending(p => p.CreatedAtUtc).FirstOrDefaultAsync(ct);
        return new OrderPaymentResponse([.. available.Select(m => new MethodResponse(m.Method.Id, m.Method.Label, m.Method.Kind))], latest is null ? null : methods.Show(latest));
    }
}

internal sealed record StartPaymentCommand(Guid OrderId, Guid UserId, string Method, string? Phone) : IRequest<Result<PaymentResponse>>;

internal sealed class StartPaymentHandler(PaymentsDbContext db, PaymentMethods methods, ISender sender, IConfiguration config, TimeProvider clock, ILogger<StartPaymentHandler> logger)
    : IRequestHandler<StartPaymentCommand, Result<PaymentResponse>>
{
    public async Task<Result<PaymentResponse>> Handle(StartPaymentCommand request, CancellationToken ct)
    {
        var order = await sender.Send(new GetCheckoutOrderQuery(request.OrderId, request.UserId), ct);
        if (order is null) return Result.NotFound();

        var (provider, method) = (await methods.ForAsync(order.Total, order.Currency, ct)).FirstOrDefault(m => m.Method.Id == request.Method);
        if (provider is null) return Result.Invalid(ResultMapping.Error("method", "Pick one of the ways to pay for this order."));

        var phone = request.Phone?.Replace(" ", "");
        if (method.Kind == CheckoutKind.Phone && (phone is null || !System.Text.RegularExpressions.Regex.IsMatch(phone, @"^\+[1-9]\d{7,14}$")))
            return Result.Invalid(ResultMapping.Error("phone", "Use the full number with country code, like +256700123456."));

        // This also gives the buyer a bit more time, once.
        var prepared = await sender.Send(new PrepareCheckoutCommand(request.OrderId, request.UserId), ct);
        if (!prepared.IsSuccess) return prepared.Map();
        order = prepared.Value;

        var now = clock.GetUtcNow().UtcDateTime;
        Payment payment;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.LockAsync(order.OrderId, ct);
            if (await db.Payments.AnyAsync(p => p.OrderId == order.OrderId && p.Status == PaymentStatus.Succeeded, ct)) return Result.Conflict("This order is already paid.");
            if (await db.Payments.AnyAsync(p => p.OrderId == order.OrderId && p.Status == PaymentStatus.Pending, ct))
                return Result.Conflict("A payment is already waiting. Finish it, or pick another way to pay.");

            // Saved before we call the provider. If the app stops halfway, we still know a payment was started.
            payment = new Payment
            {
                OrderId = order.OrderId, EventId = order.EventId, BuyerId = request.UserId, Provider = provider.Name, Method = method.Id,
                Amount = order.Total, Currency = order.Currency, Phone = method.Kind == CheckoutKind.Phone ? phone : null, NextCheckAtUtc = now.AddSeconds(10)
            };
            payment.ProviderReference = provider.ChooseReference(payment);
            db.Payments.Add(payment);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        var buyer = (await sender.Send(new GetOrderBuyersQuery([order.OrderId]), ct))[order.OrderId];
        var returnUrl = $"{(config["Web:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/')}/checkout/{order.OrderId}";
        try
        {
            // Not tied to the browser: if the buyer closes the tab now, we still want to hear the answer.
            var started = await provider.StartAsync(new PaymentStart(payment, order.Reference, buyer.Name, buyer.Email, returnUrl, order.ExpiresAtUtc), CancellationToken.None);
            payment.ProviderReference = started.ProviderReference;
            payment.RedirectUrl = started.RedirectUrl;
        }
        catch (PaymentRefusedException ex)
        {
            payment.Status = PaymentStatus.Failed;
            payment.Problem = ex.Message;
            if (ex.Details is { } details) logger.LogError("Payment {PaymentId} was refused. {Details}", payment.Id, details);
        }
        catch (Exception ex)
        {
            // We don't know if it reached them. Keep it open, so we don't lose money that may still come.
            logger.LogError(ex, "Starting payment {PaymentId} with {Provider} failed.", payment.Id, provider.Name);
            payment.Problem = "We could not reach the payment provider. Please try another way to pay.";
        }
        await db.SaveChangesAsync(CancellationToken.None);
        return methods.Show(payment);
    }
}

internal sealed record AbandonPaymentCommand(Guid PaymentId, Guid UserId) : IRequest<Result>;

internal sealed class AbandonPaymentHandler(PaymentsDbContext db, PaymentChecker checker) : IRequestHandler<AbandonPaymentCommand, Result>
{
    public async Task<Result> Handle(AbandonPaymentCommand request, CancellationToken ct)
    {
        var found = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.PaymentId && p.BuyerId == request.UserId, ct);
        if (found is null) return Result.NotFound();

        // It may have just gone through. Look before letting them pay twice.
        await checker.CheckAsync(found.Id, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(found.OrderId, ct);
        db.ChangeTracker.Clear();
        var payment = await db.Payments.SingleAsync(p => p.Id == found.Id, ct);
        if (payment.Status == PaymentStatus.Succeeded) return Result.Conflict("Good news: this payment just went through.");
        if (payment.Status == PaymentStatus.Pending) payment.Status = PaymentStatus.Abandoned;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }
}

internal sealed class CheckoutEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/orders/{orderId:guid}/payment", async (Guid orderId, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetOrderPaymentQuery(orderId, user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().Returns<OrderPaymentResponse>()
            .WithName("GetOrderPayment").WithTags("Payments").WithSummary("Ways to pay, and the latest payment");

        app.MapPost("/orders/{orderId:guid}/payment", async (Guid orderId, PayRequest body, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new StartPaymentCommand(orderId, user.RequiredId, body.Method, body.Phone), ct)).ToApiResult())
            .RequireAuthorization().RequireRateLimiting(RateLimits.Checkout).Returns<PaymentResponse>().ProducesProblem(409)
            .WithName("StartPayment").WithTags("Payments").WithSummary("Start paying for an order");

        app.MapPost("/payments/{paymentId:guid}/abandon", async (Guid paymentId, ICurrentUser user, ISender sender, CancellationToken ct) =>
                (await sender.Send(new AbandonPaymentCommand(paymentId, user.RequiredId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing().ProducesProblem(409)
            .WithName("AbandonPayment").WithTags("Payments").WithSummary("Stop waiting for a payment, to pay another way");
    }
}

/// <summary>Providers call these. A payment callback is only a hint: we always ask them for the real status.</summary>
internal sealed class Webhooks : IUnversionedEndpoint
{
    private const int MaxBytes = 256 * 1024;

    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/webhooks").DisableRateLimiting().ExcludeFromDescription().WithMetadata(new RequestSizeLimitAttribute(MaxBytes));

        // MTN uses PUT for some callbacks and POST for others.
        group.MapMethods("/{provider}", ["POST", "PUT"], async (string provider, HttpRequest request, ProviderList providers, PaymentsDbContext db, PaymentChecker checker, CancellationToken ct) =>
        {
            if (providers.FindByCallback(provider) is not { } found) return Results.NotFound();
            if (await found.ReadCallbackAsync(request, ct) is not { } callback) return Results.Unauthorized();

            var payment = await db.Payments.FirstOrDefaultAsync(p => p.Provider == found.Name
                && ((callback.Reference != null && p.ProviderReference == callback.Reference) || (p.ProviderReference == null && p.Id == callback.PaymentId)), ct);
            if (payment is null) return Results.Ok();

            if (callback.Receipt is not null || payment.ProviderReference is null)
            {
                payment.ProviderReference ??= callback.Reference;
                payment.Receipt ??= callback.Receipt;
                await db.SaveChangesAsync(ct);
            }
            db.ChangeTracker.Clear();
            await checker.CheckAsync(payment.Id, ct, evenIfFailed: true);
            return Results.Ok();
        });

        group.MapPost("/{provider}/refunds/{refundId:guid}", async (string provider, Guid refundId, HttpRequest request, ProviderList providers, PaymentsDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (providers.FindByCallback(provider) is not { } found) return Results.NotFound();
            if (await found.ReadRefundCallbackAsync(request, ct) is not { } answer) return Results.Unauthorized();

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var refund = await db.Refunds.FromSql($"select * from payments.refunds where id = {refundId} for update").SingleOrDefaultAsync(ct);
            if (refund is null || !await db.Payments.AnyAsync(p => p.Id == refund.PaymentId && p.Provider == found.Name, ct)) return Results.NotFound();
            // Done ones stay done. One that waits for a person may have been paid by hand already, so only good news changes it.
            var canChange = refund.Status is RefundStatus.Sent or RefundStatus.Pending || (refund.Status == RefundStatus.NeedsAttention && answer.State == MoneyState.Succeeded);
            if (answer.State == MoneyState.Pending || !canChange) return Results.Ok();
            refund.Record(answer, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok();
        });
    }
}
