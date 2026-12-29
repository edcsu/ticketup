using Microsoft.EntityFrameworkCore;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Reporting;

/// <summary>One set of totals. Currencies are never added together, so each one gets its own.</summary>
/// <param name="Net">What the organizer keeps: gross, minus discounts, refunds and our fee.</param>
public sealed record Totals(string Currency, int Sold, int Refunded, long Gross, long Discounts, long Refunds, long Fees, long Net);

/// <param name="Period">The first day of the period.</param>
public sealed record SalesPoint(DateOnly Period, Totals Totals);
public sealed record EventTotals(Guid EventId, string EventName, DateTime StartsAtUtc, Guid OrganizerId, Totals Totals);
public sealed record OrganizerTotals(Guid OrganizerId, string OrganizerName, Totals Totals);
public sealed record TypeTotals(string TypeName, SalesChannel Channel, string Currency, int Sold, int Refunded, long Gross, long Discounts, long Refunds);
public sealed record PromoUseTotals(string Code, string Currency, int Orders, long Discount);
public sealed record EventReport(string EventName, int CheckedIn, List<Totals> Totals, List<TypeTotals> Types, List<PromoUseTotals> PromoCodes);

public enum GroupBy { Day, Month }

internal sealed class Reports(ReportingDbContext db)
{
    /// <param name="OrganizerId">Empty for everyone. Only admins may do that.</param>
    public sealed record Filter(Guid? OrganizerId, DateOnly? From, DateOnly? To, Guid? EventId = null);

    private sealed record Row(Guid EventId, DateOnly Day, string Currency, int Sold, int Refunded, long Gross, long Discount, long RefundTotal, long Fee);

    /// <summary>Sales and fees side by side, one row per event, day and currency.</summary>
    private async Task<List<Row>> RowsAsync(Filter filter, CancellationToken ct)
    {
        var events = db.Events.Where(e => (filter.OrganizerId == null || e.OrganizerId == filter.OrganizerId) && (filter.EventId == null || e.Id == filter.EventId)).Select(e => e.Id);
        var sales = await db.Sales.Where(s => events.Contains(s.EventId) && (filter.From == null || s.Day >= filter.From) && (filter.To == null || s.Day <= filter.To))
            .GroupBy(s => new { s.EventId, s.Day, s.Currency })
            .Select(g => new Row(g.Key.EventId, g.Key.Day, g.Key.Currency, g.Sum(s => s.Sold), g.Sum(s => s.Refunded), g.Sum(s => s.Gross), g.Sum(s => s.Discount), g.Sum(s => s.RefundTotal), 0L))
            .ToListAsync(ct);
        var fees = await db.Fees.Where(f => events.Contains(f.EventId) && (filter.From == null || f.Day >= filter.From) && (filter.To == null || f.Day <= filter.To))
            .Select(f => new Row(f.EventId, f.Day, f.Currency, 0, 0, 0L, 0L, 0L, f.Amount)).ToListAsync(ct);
        return [.. sales, .. fees];
    }

    private static List<(TKey Key, Totals Totals)> Sum<TKey>(IEnumerable<Row> rows, Func<Row, TKey> by) where TKey : notnull
        => [.. rows.GroupBy(r => (Key: by(r), r.Currency)).Select(g =>
        {
            var (gross, discount, refunds, fees) = (g.Sum(r => r.Gross), g.Sum(r => r.Discount), g.Sum(r => r.RefundTotal), g.Sum(r => r.Fee));
            return (g.Key.Key, new Totals(g.Key.Currency, g.Sum(r => r.Sold), g.Sum(r => r.Refunded), gross, discount, refunds, fees, gross - discount - refunds - fees));
        })];

    public async Task<List<SalesPoint>> OverTimeAsync(Filter filter, GroupBy groupBy, CancellationToken ct)
        => [.. Sum(await RowsAsync(filter, ct), r => groupBy == GroupBy.Month ? new DateOnly(r.Day.Year, r.Day.Month, 1) : r.Day)
            .Select(x => new SalesPoint(x.Key, x.Totals)).OrderBy(p => p.Period).ThenBy(p => p.Totals.Currency)];

    /// <summary>Best sellers first. Within one currency they go by money, and events with no money go by tickets.</summary>
    public async Task<List<EventTotals>> TopEventsAsync(Filter filter, int? limit, CancellationToken ct)
    {
        var totals = Sum(await RowsAsync(filter, ct), r => r.EventId);
        var ids = totals.Select(t => t.Key).ToHashSet();
        var events = await db.Events.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        return [.. totals.Select(t => new EventTotals(t.Key, events[t.Key].Name, events[t.Key].StartsAtUtc, events[t.Key].OrganizerId, t.Totals))
            .GroupBy(t => t.Totals.Currency).OrderBy(g => g.Key)
            .SelectMany(g => g.OrderByDescending(t => t.Totals.Net).ThenByDescending(t => t.Totals.Sold).Take(limit ?? int.MaxValue))];
    }

    public async Task<List<(Guid OrganizerId, Totals Totals)>> ByOrganizerAsync(Filter filter, CancellationToken ct)
    {
        var rows = await RowsAsync(filter, ct);
        var owners = await db.Events.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.OrganizerId, ct);
        return Sum(rows, r => owners[r.EventId]);
    }

    public async Task<(List<Totals> Totals, List<TypeTotals> Types, List<PromoUseTotals> Promos)> ForEventAsync(Guid eventId, CancellationToken ct)
    {
        var totals = Sum(await RowsAsync(new Filter(null, null, null, eventId), ct), _ => 0).Select(t => t.Totals).ToList();
        var types = await db.Sales.Where(s => s.EventId == eventId).GroupBy(s => new { s.TicketTypeId, s.Channel, s.Currency })
            .Select(g => new TypeTotals(g.Max(s => s.TypeName)!, g.Key.Channel, g.Key.Currency, g.Sum(s => s.Sold), g.Sum(s => s.Refunded), g.Sum(s => s.Gross), g.Sum(s => s.Discount), g.Sum(s => s.RefundTotal)))
            .ToListAsync(ct);
        var promos = await db.Promos.Where(p => p.EventId == eventId).OrderByDescending(p => p.Orders).Select(p => new PromoUseTotals(p.Code, p.Currency, p.Orders, p.Discount)).ToListAsync(ct);
        return (totals, [.. types.OrderByDescending(t => t.Gross).ThenBy(t => t.TypeName)], promos);
    }
}
