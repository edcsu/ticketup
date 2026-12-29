using Ardalis.Result;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Events.Contracts;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Http;

namespace TicketUp.Ticketing.Endpoints;

public enum SaleState { OnSale, NotStarted, Ended, SoldOut }

/// <param name="Available">Seats someone can take right now. Zero while others are waiting in line.</param>
public sealed record TicketTypeResponse(
    Guid Id, string Name, string? Description, long Price, string Currency, int Quantity, int MaxPerOrder,
    DateTime? SalesStartUtc, DateTime? SalesEndUtc, SaleState State, int Available, int Waiting);

/// <param name="Price">In the currency's smallest unit. UGX 5,000 is 5000. KES 50.00 is also 5000.</param>
public sealed record TicketTypeRequest(
    string Name, string? Description, long Price, int Quantity, int MaxPerOrder, DateTimeOffset? SalesStart, DateTimeOffset? SalesEnd);

public sealed record CapacityRequest(int? Capacity);
public sealed record CapacityResponse(int? Capacity);

internal sealed record ListTicketTypesQuery(Guid EventId) : IRequest<Result<List<TicketTypeResponse>>>;

internal sealed class ListTicketTypesHandler(TicketingDbContext db, SeatKeeper keeper, IEventAccess access, ISender sender)
    : IRequestHandler<ListTicketTypesQuery, Result<List<TicketTypeResponse>>>
{
    public async Task<Result<List<TicketTypeResponse>>> Handle(ListTicketTypesQuery request, CancellationToken ct)
    {
        var e = (await sender.Send(new GetEventsQuery([request.EventId]), ct)).GetValueOrDefault(request.EventId);
        if (e is null || (e.Status == EventStatus.Draft && !(await access.RequireAsync(e.Id, Permission.ViewOrganizer, ct)).IsSuccess)) return Result.NotFound();

        var sales = await db.EventSales.AsNoTracking().FirstOrDefaultAsync(s => s.EventId == e.Id, ct);
        if (sales is null) return new List<TicketTypeResponse>();

        // Not locked, so this is only for showing. Buying checks again under the lock.
        var seats = await keeper.CountAsync(sales, ct);
        var waiting = await db.Waiting.Where(w => w.EventId == e.Id && w.Status == WaitingStatus.Waiting)
            .GroupBy(w => w.TicketTypeId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

        return seats.Types.Values.Where(t => !t.Archived).OrderBy(t => t.Position).ThenBy(t => t.Id).Select(t =>
        {
            var line = waiting.GetValueOrDefault(t.Id);
            var available = line > 0 ? 0 : seats.Free(t.Id);
            var state = t.SalesStartUtc > keeper.Now ? SaleState.NotStarted
                : t.SalesEndUtc <= keeper.Now || e.EndsAtUtc <= keeper.Now || e.Status == EventStatus.Cancelled ? SaleState.Ended
                : available == 0 ? SaleState.SoldOut : SaleState.OnSale;
            return new TicketTypeResponse(t.Id, t.Name, t.Description, t.Price, sales.Currency, t.Quantity, t.MaxPerOrder, t.SalesStartUtc, t.SalesEndUtc, state, available, line);
        }).ToList();
    }
}

/// <param name="TypeId">Empty to add a new type.</param>
internal sealed record SaveTicketTypeCommand(Guid EventId, Guid? TypeId, TicketTypeRequest Details) : IRequest<Result<Guid>>;

internal sealed class SaveTicketTypeValidator : AbstractValidator<SaveTicketTypeCommand>
{
    public SaveTicketTypeValidator() => RuleFor(x => x.Details).ChildRules(d =>
    {
        d.RuleFor(x => x.Name).NotEmpty().MaximumLength(80);
        d.RuleFor(x => x.Description).MaximumLength(500);
        d.RuleFor(x => x.Price).InclusiveBetween(0, 1_000_000_000);
        d.RuleFor(x => x.Quantity).InclusiveBetween(1, 1_000_000);
        d.RuleFor(x => x.MaxPerOrder).InclusiveBetween(1, 50);
        d.RuleFor(x => x.SalesEnd).GreaterThan(x => x.SalesStart).When(x => x.SalesStart is not null && x.SalesEnd is not null)
            .WithMessage("Sales must end after they start.");
    }).OverridePropertyName("");
}

internal sealed class SaveTicketTypeHandler(TicketingDbContext db, SeatKeeper keeper, IEventAccess access, ILiveUpdates live) : IRequestHandler<SaveTicketTypeCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(SaveTicketTypeCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ManageTickets, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        await using var change = await keeper.StartAsync(request.EventId, ct);
        var sales = change.Sales;
        if (sales.Closed) return Result.Conflict("This event was cancelled.");
        var seats = await keeper.CountAsync(sales, ct);
        var details = request.Details;

        if (seats.Types.Values.Any(t => !t.Archived && t.Id != request.TypeId && string.Equals(t.Name, details.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            return Result.Invalid(ResultMapping.Error("name", "Another ticket type already has this name."));

        TicketType type;
        if (request.TypeId is { } id)
        {
            if (!seats.Types.TryGetValue(id, out type!) || type.Archived) return Result.NotFound();
            if (details.Quantity < seats.Taken(id))
                return Result.Invalid(ResultMapping.Error("quantity", $"{seats.Taken(id)} are already sold or held, so it can't be less than that."));
        }
        else
        {
            type = new TicketType { EventId = request.EventId, Name = "", Position = seats.Types.Count };
            db.TicketTypes.Add(type);
        }

        type.Name = details.Name.Trim();
        type.Description = string.IsNullOrWhiteSpace(details.Description) ? null : details.Description.Trim();
        type.Price = details.Price;
        type.Quantity = details.Quantity;
        type.MaxPerOrder = details.MaxPerOrder;
        type.SalesStartUtc = details.SalesStart?.UtcDateTime;
        type.SalesEndUtc = details.SalesEnd?.UtcDateTime;
        await db.SaveChangesAsync(ct);
        await keeper.AdvanceLineAsync(sales, ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(request.EventId);
        return type.Id;
    }
}

internal sealed record RemoveTicketTypeCommand(Guid EventId, Guid TypeId) : IRequest<Result>;

internal sealed class RemoveTicketTypeHandler(TicketingDbContext db, SeatKeeper keeper, IEventAccess access, ILiveUpdates live) : IRequestHandler<RemoveTicketTypeCommand, Result>
{
    public async Task<Result> Handle(RemoveTicketTypeCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ManageTickets, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        await using var change = await keeper.StartAsync(request.EventId, ct);
        var type = await db.TicketTypes.FirstOrDefaultAsync(t => t.Id == request.TypeId && t.EventId == request.EventId && !t.Archived, ct);
        if (type is null) return Result.NotFound();

        if (await db.Orders.AnyAsync(o => o.Lines.Any(l => l.TicketTypeId == type.Id), ct)) type.Archived = true;
        else db.TicketTypes.Remove(type);
        foreach (var entry in await db.Waiting.Where(w => w.TicketTypeId == type.Id && w.Status == WaitingStatus.Waiting).ToListAsync(ct)) entry.Status = WaitingStatus.Left;

        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(request.EventId);
        return Result.Success();
    }
}

internal sealed record SetCapacityCommand(Guid EventId, int? Capacity) : IRequest<Result>;

internal sealed class SetCapacityHandler(TicketingDbContext db, SeatKeeper keeper, IEventAccess access, ILiveUpdates live) : IRequestHandler<SetCapacityCommand, Result>
{
    public async Task<Result> Handle(SetCapacityCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ManageTickets, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        await using var change = await keeper.StartAsync(request.EventId, ct);
        var sales = change.Sales;
        var seats = await keeper.CountAsync(sales, ct);
        var taken = seats.Types.Keys.Sum(seats.Taken);
        if (request.Capacity < Math.Max(taken, 1))
            return Result.Invalid(ResultMapping.Error("capacity", taken > 0 ? $"{taken} are already sold or held, so it can't be less than that." : "It must be at least 1."));

        sales.Capacity = request.Capacity;
        await db.SaveChangesAsync(ct);
        await keeper.AdvanceLineAsync(sales, ct);
        await change.CommitAsync(ct);
        await live.EventChangedAsync(request.EventId);
        return Result.Success();
    }
}

internal sealed class TicketTypeEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/events/{eventId:guid}/ticket-types", async (Guid eventId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListTicketTypesQuery(eventId), ct)).ToApiResult())
            .Returns<List<TicketTypeResponse>>()
            .WithName("ListTicketTypes").WithTags("Tickets").WithSummary("Ticket types, prices and what's left");

        app.MapPost("/events/{eventId:guid}/ticket-types", async (Guid eventId, TicketTypeRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new SaveTicketTypeCommand(eventId, null, body), ct)).ToApiResult())
            .RequireAuthorization().Returns<Guid>()
            .WithName("AddTicketType").WithTags("Tickets").WithSummary("Add a ticket type");

        app.MapPut("/events/{eventId:guid}/ticket-types/{typeId:guid}", async (Guid eventId, Guid typeId, TicketTypeRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new SaveTicketTypeCommand(eventId, typeId, body), ct)).ToApiResult())
            .RequireAuthorization().Returns<Guid>()
            .WithName("UpdateTicketType").WithTags("Tickets").WithSummary("Change a ticket type. Orders already started keep their price");

        app.MapDelete("/events/{eventId:guid}/ticket-types/{typeId:guid}", async (Guid eventId, Guid typeId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new RemoveTicketTypeCommand(eventId, typeId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("RemoveTicketType").WithTags("Tickets").WithSummary("Take a ticket type off sale. Sold tickets keep working");

        app.MapGet("/events/{eventId:guid}/capacity", async (Guid eventId, IEventAccess access, TicketingDbContext db, CancellationToken ct) =>
            {
                var allowed = await access.RequireAsync(eventId, Permission.ManageTickets, ct);
                return allowed.IsSuccess
                    ? Results.Ok(new CapacityResponse(await db.EventSales.Where(s => s.EventId == eventId).Select(s => s.Capacity).FirstOrDefaultAsync(ct)))
                    : allowed.ToApiResult();
            })
            .RequireAuthorization().Returns<CapacityResponse>()
            .WithName("GetCapacity").WithTags("Tickets").WithSummary("The overall seat limit, if there is one");

        app.MapPut("/events/{eventId:guid}/capacity", async (Guid eventId, CapacityRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new SetCapacityCommand(eventId, body.Capacity), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("SetCapacity").WithTags("Tickets").WithSummary("Limit seats across all ticket types, or remove the limit");
    }
}
