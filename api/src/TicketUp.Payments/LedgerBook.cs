using Microsoft.EntityFrameworkCore;

namespace TicketUp.Payments;

/// <param name="Total">Everything we owe, including events still to come.</param>
/// <param name="Payable">What can be paid now, from events that are over. Below zero means refunds came after a payout.</param>
public sealed record Balance(string Currency, long Total, long Payable, long Sales, long Fees, long Refunds, long PaidOut);

internal sealed class LedgerBook(PaymentsDbContext db, TimeProvider clock)
{
    /// <summary>Works out balances per organizer and currency. Leave the ID empty for everyone.</summary>
    public async Task<Dictionary<Guid, List<Balance>>> BalancesAsync(Guid? organizerId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await (from entry in db.Ledger
                          join end in db.EventEnds on entry.EventId equals end.EventId into ends
                          from end in ends.DefaultIfEmpty()
                          where organizerId == null || entry.OrganizerId == organizerId
                          // Payouts have no event and always count.
                          let isPayable = entry.EventId == null || (end != null && end.EndsAtUtc <= now)
                          group new { entry.Kind, entry.Amount, isPayable } by new { entry.OrganizerId, entry.Currency } into g
                          select new
                          {
                              g.Key.OrganizerId,
                              g.Key.Currency,
                              Total = g.Sum(x => x.Amount),
                              Payable = g.Sum(x => x.isPayable ? x.Amount : 0),
                              Sales = g.Sum(x => x.Kind == LedgerKind.Sale ? x.Amount : 0),
                              Fees = g.Sum(x => x.Kind == LedgerKind.Fee || x.Kind == LedgerKind.FeeReturned ? x.Amount : 0),
                              Refunds = g.Sum(x => x.Kind == LedgerKind.Refund ? x.Amount : 0),
                              PaidOut = g.Sum(x => x.Kind == LedgerKind.Payout ? x.Amount : 0)
                          }).ToListAsync(ct);

        return rows.GroupBy(r => r.OrganizerId).ToDictionary(g => g.Key,
            g => g.OrderBy(r => r.Currency).Select(r => new Balance(r.Currency, r.Total, r.Payable, r.Sales, -r.Fees, -r.Refunds, -r.PaidOut)).ToList());
    }
}
