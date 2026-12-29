using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.Events.Contracts;
using TicketUp.Exports;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;
using IResult = Microsoft.AspNetCore.Http.IResult;

namespace TicketUp.Reporting.Endpoints;

internal sealed class ReportEndpoints : IEndpoint
{
    private const int TopCount = 10;

    /// <summary>The money columns every report shares.</summary>
    private static ExportColumn<T>[] MoneyColumns<T>(Func<T, Totals> of) =>
    [
        new("Currency", x => of(x).Currency, 0.8), new("Sold", x => of(x).Sold, 0.7), new("Refunded", x => of(x).Refunded, 0.8),
        new("Gross", x => Money.ToMajor(of(x).Gross, of(x).Currency)), new("Discounts", x => Money.ToMajor(of(x).Discounts, of(x).Currency)),
        new("Refunds", x => Money.ToMajor(of(x).Refunds, of(x).Currency)), new("Fees", x => Money.ToMajor(of(x).Fees, of(x).Currency)),
        new("Net", x => Money.ToMajor(of(x).Net, of(x).Currency))
    ];

    private static readonly ExportTable<SalesPoint> SalesTable = new("sales", "Sales over time", [new("Period", p => p.Period), .. MoneyColumns<SalesPoint>(p => p.Totals)]);
    private static readonly ExportTable<EventTotals> EventsTable = new("top-events", "Top events",
        [new("Event", e => e.EventName, 2), new("Date", e => e.StartsAtUtc, 1.2), .. MoneyColumns<EventTotals>(e => e.Totals)]);
    private static readonly ExportTable<OrganizerTotals> OrganizersTable = new("organizers", "Sales by organizer",
        [new("Organizer", o => o.OrganizerName, 2), .. MoneyColumns<OrganizerTotals>(o => o.Totals)]);
    private static readonly ExportTable<TypeTotals> TypesTable = new("event-sales", "Event sales",
    [
        new("Ticket", t => t.TypeName, 1.5), new("Channel", t => t.Channel), new("Currency", t => t.Currency, 0.8), new("Sold", t => t.Sold, 0.7), new("Refunded", t => t.Refunded, 0.8),
        new("Gross", t => Money.ToMajor(t.Gross, t.Currency)), new("Discounts", t => Money.ToMajor(t.Discounts, t.Currency)), new("Refunds", t => Money.ToMajor(t.Refunds, t.Currency))
    ]);

    public void Map(IEndpointRouteBuilder app)
    {
        // The same reports twice: one organizer's own numbers, and everyone's for admins.
        MapReports(app.MapGroup("/organizers/{organizerId:guid}/reports").RequireAuthorization().WithTags("Reports"), "Organizer",
            async (http, ct) =>
            {
                var id = Guid.Parse((string)http.Request.RouteValues["organizerId"]!);
                var allowed = await http.RequestServices.GetRequiredService<IOrganizerAccess>().RequireAsync(id, Permission.ViewReports, ct: ct);
                return allowed.IsSuccess ? Result<Guid?>.Success(id) : allowed;
            });
        var admin = app.MapGroup("/admin/reports").RequireAuthorization(Policies.Admin).WithTags("Admin");
        MapReports(admin, "Admin", (_, _) => Task.FromResult(Result<Guid?>.Success(null)));

        admin.MapGet("/organizers", async (DateOnly? from, DateOnly? to, Reports reports, ISender sender, CancellationToken ct) => Results.Ok(await OrganizersAsync(from, to, reports, sender, ct)))
            .Returns<List<OrganizerTotals>>().WithName("ReportOrganizers").WithSummary("Totals per organizer");
        admin.MapGet("/organizers/export", async (DateOnly? from, DateOnly? to, string? format, Reports reports, ISender sender, Exporter exporter, CancellationToken ct) =>
                await exporter.CreateAsync(format, OrganizersTable with { Subtitle = Dates(from, to) }, (await OrganizersAsync(from, to, reports, sender, ct)).ToAsyncEnumerable(), null, ct))
            .IsExport().WithName("ExportReportOrganizers").WithSummary("Download totals per organizer");

        app.MapGet("/events/{eventId:guid}/report", async (Guid eventId, IEventAccess access, Reports reports, ISender sender, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(eventId, Permission.ViewReports, ct);
                if (!allowed.IsSuccess) return allowed.ToApiResult();
                var (totals, types, promos) = await reports.ForEventAsync(eventId, ct);
                var used = (await sender.Send(new CountTicketsQuery(eventId), ct)).Used;
                return Results.Ok(new EventReport(allowed.Value.Name, used, totals, types, promos));
            })
            .RequireAuthorization().Returns<EventReport>().WithTags("Reports").WithName("GetEventReport").WithSummary("One event: by ticket type, with fees and promo codes");
        app.MapGet("/events/{eventId:guid}/report/export", async (Guid eventId, string? format, IEventAccess access, Reports reports, Exporter exporter, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(eventId, Permission.ViewReports, ct);
                return allowed.IsSuccess
                    ? await exporter.CreateAsync(format, TypesTable with { Subtitle = allowed.Value.Name }, (await reports.ForEventAsync(eventId, ct)).Types.ToAsyncEnumerable(), eventId.ToString(), ct)
                    : allowed.ToApiResult();
            })
            .RequireAuthorization().IsExport().WithTags("Reports").WithName("ExportEventReport").WithSummary("Download one event's sales by ticket type");
    }

    /// <param name="scope">Checks access and says whose numbers to show. Null means everyone's.</param>
    private static void MapReports(RouteGroupBuilder group, string name, Func<HttpContext, CancellationToken, Task<Result<Guid?>>> scope)
    {
        async Task<IResult> ForAsync(HttpContext http, DateOnly? from, DateOnly? to, Func<Reports.Filter, Task<IResult>> show, CancellationToken ct)
        {
            var allowed = await scope(http, ct);
            return allowed.IsSuccess ? await show(new Reports.Filter(allowed.Value, from, to)) : allowed.ToApiResult();
        }

        group.MapGet("/sales", (HttpContext http, DateOnly? from, DateOnly? to, GroupBy? groupBy, Reports reports, CancellationToken ct) =>
                ForAsync(http, from, to, async f => Results.Ok(await reports.OverTimeAsync(f, groupBy ?? GroupBy.Day, ct)), ct))
            .Returns<List<SalesPoint>>().WithName($"{name}ReportSales").WithSummary("Sales by day or month");
        group.MapGet("/sales/export", (HttpContext http, DateOnly? from, DateOnly? to, GroupBy? groupBy, string? format, Reports reports, Exporter exporter, CancellationToken ct) =>
                ForAsync(http, from, to, async f => await exporter.CreateAsync(format, SalesTable with { Subtitle = Dates(from, to) },
                    (await reports.OverTimeAsync(f, groupBy ?? GroupBy.Day, ct)).ToAsyncEnumerable(), f.OrganizerId?.ToString(), ct), ct))
            .IsExport().WithName($"{name}ExportReportSales").WithSummary("Download sales by day or month");

        group.MapGet("/top-events", (HttpContext http, DateOnly? from, DateOnly? to, Reports reports, CancellationToken ct) =>
                ForAsync(http, from, to, async f => Results.Ok(await reports.TopEventsAsync(f, TopCount, ct)), ct))
            .Returns<List<EventTotals>>().WithName($"{name}ReportTopEvents").WithSummary("Best selling events, per currency");
        group.MapGet("/top-events/export", (HttpContext http, DateOnly? from, DateOnly? to, string? format, Reports reports, Exporter exporter, CancellationToken ct) =>
                ForAsync(http, from, to, async f => await exporter.CreateAsync(format, EventsTable with { Subtitle = Dates(from, to) },
                    (await reports.TopEventsAsync(f, null, ct)).ToAsyncEnumerable(), f.OrganizerId?.ToString(), ct), ct))
            .IsExport().WithName($"{name}ExportReportTopEvents").WithSummary("Download sales per event");
    }

    private static async Task<List<OrganizerTotals>> OrganizersAsync(DateOnly? from, DateOnly? to, Reports reports, ISender sender, CancellationToken ct)
    {
        var totals = await reports.ByOrganizerAsync(new Reports.Filter(null, from, to), ct);
        var organizers = await sender.Send(new GetOrganizersQuery([.. totals.Select(t => t.OrganizerId).Distinct()]), ct);
        return [.. totals.Select(t => new OrganizerTotals(t.OrganizerId, organizers.GetValueOrDefault(t.OrganizerId)?.Name ?? "", t.Totals)).OrderBy(o => o.OrganizerName).ThenBy(o => o.Totals.Currency)];
    }

    private static string? Dates(DateOnly? from, DateOnly? to) => (from, to) switch
    {
        (null, null) => null,
        (_, null) => $"From {from:yyyy-MM-dd}",
        (null, _) => $"Until {to:yyyy-MM-dd}",
        _ => $"{from:yyyy-MM-dd} to {to:yyyy-MM-dd}"
    };
}
