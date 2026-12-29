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
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Events.Endpoints;

public sealed record EventRequest(string Name, string Description, string Venue, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Currency);

internal sealed class EventRequestValidator : AbstractValidator<EventRequest>
{
    public EventRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Description).NotEmpty().MaximumLength(5000);
        RuleFor(x => x.Venue).NotEmpty().MaximumLength(200);
        RuleFor(x => x.EndsAt).GreaterThan(x => x.StartsAt).WithMessage("The end must be after the start.");
        RuleFor(x => x.Currency).Must(Money.IsSupported).When(x => x.Currency is not null)
            .WithMessage($"Pick one of {string.Join(", ", Money.Currencies)}.");
    }
}

internal sealed record CreateEventCommand(Guid OrganizerId, EventRequest Details) : IRequest<Result<Guid>>;

internal sealed class CreateEventValidator : AbstractValidator<CreateEventCommand>
{
    public CreateEventValidator() => RuleFor(x => x.Details).SetValidator(new EventRequestValidator()).OverridePropertyName("");
}

internal sealed class CreateEventHandler(EventsDbContext db, IOrganizerAccess access, TimeProvider clock) : IRequestHandler<CreateEventCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateEventCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.OrganizerId, Permission.EditEvents, ct: ct);
        if (!allowed.IsSuccess) return allowed;

        var details = request.Details;
        if (details.EndsAt <= clock.GetUtcNow()) return Result.Invalid(ResultMapping.Error("endsAt", "The event must end in the future."));

        var e = new Event
        {
            OrganizerId = request.OrganizerId,
            Name = details.Name.Trim(),
            Description = details.Description.Trim(),
            Venue = details.Venue.Trim(),
            StartsAtUtc = details.StartsAt.UtcDateTime,
            EndsAtUtc = details.EndsAt.UtcDateTime,
            Currency = details.Currency ?? Money.DefaultCurrency
        };
        e.Raise(new EventSaved(e.Id, PlansChanged: false));
        db.Events.Add(e);
        await db.SaveChangesAsync(ct);
        return Result.Created(e.Id, $"/api/v1/events/{e.Id}");
    }
}

internal sealed record UpdateEventCommand(Guid EventId, EventRequest Details) : IRequest<Result>;

internal sealed class UpdateEventValidator : AbstractValidator<UpdateEventCommand>
{
    public UpdateEventValidator() => RuleFor(x => x.Details).SetValidator(new EventRequestValidator()).OverridePropertyName("");
}

internal sealed class UpdateEventHandler(EventsDbContext db, IEventAccess access, ISender sender, ILiveUpdates live, TimeProvider clock) : IRequestHandler<UpdateEventCommand, Result>
{
    public async Task<Result> Handle(UpdateEventCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.EditEvents, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var e = await db.Events.SingleAsync(x => x.Id == request.EventId, ct);
        if (e.Status == EventStatus.Cancelled) return Result.Conflict("This event was cancelled, so it can't be changed.");

        var details = request.Details;
        var now = clock.GetUtcNow().UtcDateTime;
        var (starts, ends) = (details.StartsAt.UtcDateTime, details.EndsAt.UtcDateTime);

        // Organizers are paid after the end date, so it can't be moved into the past or changed once it's over.
        if (ends != e.EndsAtUtc && (ends <= now || e.EndsAtUtc <= now))
            return Result.Invalid(ResultMapping.Error("endsAt", e.EndsAtUtc <= now ? "This event is over, so its dates can't change." : "The event must end in the future."));

        if (details.Currency is { } currency && currency != e.Currency)
        {
            var changed = await sender.Send(new SetEventCurrencyCommand(e.Id, currency), ct);
            if (!changed.IsSuccess) return changed;
        }

        var plansChanged = e.Status == EventStatus.Published && (starts != e.StartsAtUtc || ends != e.EndsAtUtc || details.Venue.Trim() != e.Venue);
        e.Name = details.Name.Trim();
        e.Description = details.Description.Trim();
        e.Venue = details.Venue.Trim();
        e.StartsAtUtc = starts;
        e.EndsAtUtc = ends;
        e.Currency = details.Currency ?? e.Currency;
        e.Raise(new EventSaved(e.Id, plansChanged));
        await db.SaveChangesAsync(ct);
        await live.EventChangedAsync(e.Id);
        return Result.Success();
    }
}

internal sealed record PublishEventCommand(Guid EventId) : IRequest<Result>;

internal sealed class PublishEventHandler(EventsDbContext db, IEventAccess access, TimeProvider clock) : IRequestHandler<PublishEventCommand, Result>
{
    public async Task<Result> Handle(PublishEventCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.EditEvents, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var e = await db.Events.SingleAsync(x => x.Id == request.EventId, ct);
        if (e.Status == EventStatus.Published) return Result.Success();
        if (e.Status == EventStatus.Cancelled) return Result.Conflict("This event was cancelled, so it can't be published.");
        if (e.EndsAtUtc <= clock.GetUtcNow().UtcDateTime) return Result.Conflict("This event is already over. Change its dates first.");

        e.Status = EventStatus.Published;
        e.Raise(new EventSaved(e.Id, PlansChanged: false));
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed record CancelEventCommand(Guid EventId) : IRequest<Result>;

internal sealed class CancelEventHandler(EventsDbContext db, IEventAccess access, ILiveUpdates live, TimeProvider clock) : IRequestHandler<CancelEventCommand, Result>
{
    public async Task<Result> Handle(CancelEventCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.EditEvents, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var e = await db.Events.SingleAsync(x => x.Id == request.EventId, ct);
        if (e.Status == EventStatus.Cancelled) return Result.Success();
        if (e.EndsAtUtc <= clock.GetUtcNow().UtcDateTime) return Result.Conflict("This event is over. Refund orders one by one instead.");

        // Sales check this status, so they stop as soon as this is saved. Refunds follow in the background.
        e.Status = EventStatus.Cancelled;
        e.Raise(new EventCancelled(e.Id));
        await db.SaveChangesAsync(ct);
        await live.EventChangedAsync(e.Id);
        return Result.Success();
    }
}

internal sealed class ManageEvents : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/organizers/{organizerId:guid}/events", async (Guid organizerId, EventRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new CreateEventCommand(organizerId, body), ct)).ToApiResult())
            .RequireAuthorization().Returns<Guid>(201)
            .WithName("CreateEvent").WithTags("Events").WithSummary("Create a draft event");

        app.MapPut("/events/{eventId:guid}", async (Guid eventId, EventRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new UpdateEventCommand(eventId, body), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing().ProducesProblem(409)
            .WithName("UpdateEvent").WithTags("Events").WithSummary("Change an event");

        app.MapPost("/events/{eventId:guid}/publish", async (Guid eventId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new PublishEventCommand(eventId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing().ProducesProblem(409)
            .WithName("PublishEvent").WithTags("Events").WithSummary("Make a draft public");

        app.MapPost("/events/{eventId:guid}/cancel", async (Guid eventId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new CancelEventCommand(eventId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing().ProducesProblem(409)
            .WithName("CancelEvent").WithTags("Events").WithSummary("Cancel an event. Sales stop at once and everyone is refunded");
    }
}
