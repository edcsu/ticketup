using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TicketUp.Events.Contracts;
using TicketUp.Payments.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Outbox;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Payments;

/// <summary>Adds a sale and our fee to what we owe the organizer.</summary>
internal sealed class RecordSale(PaymentsDbContext db, ISender sender, IConfiguration config) : InboxHandler<OrderCompleted, PaymentsDbContext>(db)
{
    protected override async Task HandleAsync(OrderCompleted e, CancellationToken ct)
    {
        if (e.Channel != SalesChannel.Online || e.Total == 0) return;

        var info = (await sender.Send(new GetEventsQuery([e.EventId]), ct))[e.EventId];
        var fee = Money.Share(e.Total, config.GetValue("Payments:FeeBasisPoints", 100));
        LedgerEntry Entry(LedgerKind kind, long amount) => new()
        {
            OrganizerId = info.OrganizerId, EventId = e.EventId, OrderId = e.OrderId, Currency = e.Currency,
            Kind = kind, Amount = amount, Reference = $"{kind}:{e.OrderId}", AtUtc = e.CompletedAtUtc
        };
        Db.Ledger.AddRange(Entry(LedgerKind.Sale, e.Total), Entry(LedgerKind.Fee, -fee));

        var payment = await Db.Payments.Where(p => p.OrderId == e.OrderId && p.Status == PaymentStatus.Succeeded).OrderBy(p => p.SucceededAtUtc).FirstAsync(ct);
        payment.Raise(new FeeRecorded(e.EventId, e.Currency, fee, e.CompletedAtUtc));
    }
}

/// <summary>Takes a refund off what we owe right away, then queues sending the money back.</summary>
internal sealed class StartRefund(PaymentsDbContext db, TimeProvider clock) : InboxHandler<TicketsRefunded, PaymentsDbContext>(db)
{
    protected override async Task HandleAsync(TicketsRefunded e, CancellationToken ct)
    {
        if (e.Channel != SalesChannel.Online || e.Total == 0) return;
        await Db.LockAsync(e.OrderId, ct);

        // If the sale isn't recorded yet this throws, and the event is tried again a moment later.
        var entries = await Db.Ledger.Where(l => l.OrderId == e.OrderId).ToListAsync(ct);
        var sale = entries.Single(l => l.Kind == LedgerKind.Sale);
        var fee = -entries.Single(l => l.Kind == LedgerKind.Fee).Amount;

        // Give back the matching part of our fee. Counting from the running total means a full refund returns exactly all of it.
        var refundedSoFar = -entries.Where(l => l.Kind == LedgerKind.Refund).Sum(l => l.Amount) + e.Total;
        var feeReturned = (long)Math.Round((decimal)fee * refundedSoFar / sale.Amount, MidpointRounding.AwayFromZero)
            - entries.Where(l => l.Kind == LedgerKind.FeeReturned).Sum(l => l.Amount);

        LedgerEntry Entry(LedgerKind kind, long amount) => new()
        {
            OrganizerId = sale.OrganizerId, EventId = e.EventId, OrderId = e.OrderId, Currency = e.Currency,
            Kind = kind, Amount = amount, Reference = $"{kind}:{e.RefundId}", AtUtc = e.RequestedAtUtc
        };
        Db.Ledger.AddRange(Entry(LedgerKind.Refund, -e.Total), Entry(LedgerKind.FeeReturned, feeReturned));

        var payment = await Db.Payments.Where(p => p.OrderId == e.OrderId && p.Status == PaymentStatus.Succeeded).OrderBy(p => p.SucceededAtUtc).FirstAsync(ct);
        var refund = new Refund
        {
            Id = e.RefundId, PaymentId = payment.Id, OrderId = e.OrderId, Amount = e.Total, Currency = e.Currency,
            TicketIds = [.. e.Tickets.Where(t => t.Amount > 0).Select(t => t.TicketId)], Reason = e.Reason, NextAttemptAtUtc = clock.GetUtcNow().UtcDateTime
        };
        refund.Raise(new FeeRecorded(e.EventId, e.Currency, -feeReturned, e.RequestedAtUtc));
        Db.Refunds.Add(refund);
    }
}

/// <summary>A payment that never became a sale. The organizer's balance isn't touched.</summary>
internal sealed class ReturnUnusedPayment(PaymentsDbContext db, TimeProvider clock) : InboxHandler<PaymentNotNeeded, PaymentsDbContext>(db)
{
    protected override async Task HandleAsync(PaymentNotNeeded e, CancellationToken ct)
    {
        var payment = await Db.Payments.SingleAsync(p => p.Id == e.PaymentId, ct);
        Db.Refunds.Add(new Refund
        {
            PaymentId = payment.Id, OrderId = e.OrderId, Amount = payment.Amount, Currency = payment.Currency, Reason = e.Reason, NextAttemptAtUtc = clock.GetUtcNow().UtcDateTime
        });
    }
}

internal sealed class RememberEventEnd(PaymentsDbContext db, ISender sender) : InboxHandler<EventSaved, PaymentsDbContext>(db)
{
    protected override async Task HandleAsync(EventSaved e, CancellationToken ct)
    {
        var info = (await sender.Send(new GetEventsQuery([e.EventId]), ct))[e.EventId];
        var end = await Db.EventEnds.FindAsync([e.EventId], ct);
        if (end is null)
        {
            end = new EventEnd { EventId = e.EventId, OrganizerId = info.OrganizerId };
            Db.EventEnds.Add(end);
        }
        end.EndsAtUtc = info.EndsAtUtc;
    }
}
