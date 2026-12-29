using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.Payments.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Outbox;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Reporting;

internal static class DailyRows
{
    public static async Task<DailySales> RowAsync(this ReportingDbContext db, Guid eventId, Guid typeId, DateOnly day, SalesChannel channel, string currency, CancellationToken ct)
    {
        bool Same(DailySales s) => s.EventId == eventId && s.TicketTypeId == typeId && s.Day == day && s.Channel == channel && s.Currency == currency;
        var row = db.Sales.Local.FirstOrDefault(Same)
            ?? await db.Sales.FirstOrDefaultAsync(s => s.EventId == eventId && s.TicketTypeId == typeId && s.Day == day && s.Channel == channel && s.Currency == currency, ct);
        if (row is not null) return row;

        row = new DailySales { EventId = eventId, TicketTypeId = typeId, Day = day, Channel = channel, Currency = currency };
        db.Sales.Add(row);
        return row;
    }
}

internal sealed class AddSale(ReportingDbContext db, LocalTime time) : InboxHandler<OrderCompleted, ReportingDbContext>(db)
{
    protected override async Task HandleAsync(OrderCompleted e, CancellationToken ct)
    {
        foreach (var line in e.Lines)
        {
            var row = await Db.RowAsync(e.EventId, line.TicketTypeId, time.DayOf(e.CompletedAtUtc), e.Channel, e.Currency, ct);
            row.TypeName = line.TypeName;
            row.Sold += line.Quantity;
            row.Gross += line.Gross;
            row.Discount += line.Discount;
        }

        if (e.PromoCode is null) return;
        var promo = await Db.Promos.FirstOrDefaultAsync(p => p.EventId == e.EventId && p.Code == e.PromoCode && p.Currency == e.Currency, ct);
        if (promo is null)
        {
            promo = new PromoTotals { EventId = e.EventId, Code = e.PromoCode, Currency = e.Currency };
            Db.Promos.Add(promo);
        }
        promo.Orders++;
        promo.Discount += e.Lines.Sum(l => l.Discount);
    }
}

internal sealed class AddRefund(ReportingDbContext db, LocalTime time) : InboxHandler<TicketsRefunded, ReportingDbContext>(db)
{
    protected override async Task HandleAsync(TicketsRefunded e, CancellationToken ct)
    {
        foreach (var type in e.Tickets.GroupBy(t => t.TicketTypeId))
        {
            var row = await Db.RowAsync(e.EventId, type.Key, time.DayOf(e.RequestedAtUtc), e.Channel, e.Currency, ct);
            if (row.TypeName == "") row.TypeName = await Db.Sales.Where(s => s.TicketTypeId == type.Key && s.TypeName != "").Select(s => s.TypeName).FirstOrDefaultAsync(ct) ?? "";
            row.Refunded += type.Count();
            row.RefundTotal += type.Sum(t => t.Amount);
        }
    }
}

internal sealed class AddFee(ReportingDbContext db, LocalTime time) : InboxHandler<FeeRecorded, ReportingDbContext>(db)
{
    protected override async Task HandleAsync(FeeRecorded e, CancellationToken ct)
    {
        var day = time.DayOf(e.AtUtc);
        var row = await Db.Fees.FirstOrDefaultAsync(f => f.EventId == e.EventId && f.Day == day && f.Currency == e.Currency, ct);
        if (row is null)
        {
            row = new DailyFees { EventId = e.EventId, Day = day, Currency = e.Currency };
            Db.Fees.Add(row);
        }
        row.Amount += e.Amount;
    }
}

internal sealed class RememberEvent(ReportingDbContext db, ISender sender) : InboxHandler<EventSaved, ReportingDbContext>(db)
{
    protected override async Task HandleAsync(EventSaved e, CancellationToken ct)
    {
        var info = (await sender.Send(new GetEventsQuery([e.EventId]), ct))[e.EventId];
        var row = await Db.Events.FindAsync([e.EventId], ct);
        if (row is null)
        {
            row = new ReportedEvent { Id = e.EventId, OrganizerId = info.OrganizerId, Name = info.Name };
            Db.Events.Add(row);
        }
        row.Name = info.Name;
        row.StartsAtUtc = info.StartsAtUtc;
    }
}
