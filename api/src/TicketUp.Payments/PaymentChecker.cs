using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketUp.Payments.Contracts;
using TicketUp.Payments.Providers;
using TicketUp.SharedKernel;

namespace TicketUp.Payments;

/// <summary>Asks the provider how a payment is going, and records the answer once.</summary>
internal sealed class PaymentChecker(PaymentsDbContext db, ProviderList providers, ILiveUpdates live, TimeProvider clock, ILogger<PaymentChecker> logger)
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);

    public async Task CheckAsync(Guid paymentId, CancellationToken ct)
    {
        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId, ct);
        if (!IsOpen(payment)) return;

        // Ask first, without holding a lock while we wait for the provider.
        var answer = payment.ProviderReference is null ? new ProviderAnswer(MoneyState.Pending) : await providers.Get(payment.Provider).GetStatusAsync(payment, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(payment.OrderId, ct);
        payment = await db.Payments.SingleAsync(p => p.Id == paymentId, ct);
        if (!IsOpen(payment)) return; // Someone else recorded it while we were asking.

        var now = clock.GetUtcNow().UtcDateTime;
        var age = now - payment.CreatedAtUtc;
        switch (answer.State)
        {
            case MoneyState.Succeeded when answer.Amount != payment.Amount || answer.Currency != payment.Currency:
                payment.Status = PaymentStatus.NeedsReview;
                payment.Problem = $"We expected {Money.Format(payment.Amount, payment.Currency)} but {answer.Currency} {answer.Amount} came.";
                logger.LogError("Payment {PaymentId} came with the wrong amount or currency.", payment.Id);
                break;
            case MoneyState.Succeeded:
                payment.Status = PaymentStatus.Succeeded;
                payment.SucceededAtUtc = now;
                payment.Problem = null;
                payment.Raise(new PaymentSucceeded(payment.Id, payment.OrderId, payment.Amount, payment.Currency));
                break;
            case MoneyState.Failed:
                payment.Status = PaymentStatus.Failed;
                payment.Problem = answer.Problem ?? "The payment didn't go through.";
                break;
            case MoneyState.Pending when age > GiveUpAfter:
                payment.Status = PaymentStatus.Failed;
                payment.Problem = "No answer from the provider after a day.";
                break;
            default:
                // Check often at first, then less and less.
                payment.NextCheckAtUtc = now + TimeSpan.FromSeconds(Math.Clamp(age.TotalSeconds / 4, 5, 600));
                break;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (!IsOpen(payment)) await live.OrderChangedAsync(payment.BuyerId, payment.OrderId);
    }

    private static bool IsOpen(Payment payment) => payment.Status is PaymentStatus.Pending or PaymentStatus.Abandoned;
}
