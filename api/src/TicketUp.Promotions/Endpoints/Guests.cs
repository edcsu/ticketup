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

namespace TicketUp.Promotions.Endpoints;

public sealed record GuestRequest(string Name, string Email, Guid TicketTypeId, int Quantity);
public sealed record GuestResponse(Guid Id, string Name, string Email, string TypeName, int Quantity, Guid OrderId, DateTime CreatedAtUtc);

internal sealed record AddGuestCommand(Guid EventId, string Name, string Email, Guid TicketTypeId, int Quantity) : IRequest<Result<Guid>>;

internal sealed class AddGuestValidator : AbstractValidator<AddGuestCommand>
{
    public AddGuestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Quantity).InclusiveBetween(1, 20);
    }
}

internal sealed class AddGuestHandler(PromotionsDbContext db, IEventAccess access, ISender sender) : IRequestHandler<AddGuestCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(AddGuestCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ManagePromotions, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var (name, email) = (request.Name.Trim(), request.Email.Trim());
        var issued = await sender.Send(new IssueGuestTicketsCommand(request.EventId, request.TicketTypeId, name, email, request.Quantity), ct);
        if (!issued.IsSuccess) return issued;

        var type = (await sender.Send(new GetTicketTypesQuery(request.EventId), ct)).Single(t => t.Id == request.TicketTypeId);
        var guest = new Guest { EventId = request.EventId, Name = name, Email = email, TicketTypeId = type.Id, TypeName = type.Name, Quantity = request.Quantity, OrderId = issued.Value };
        db.Guests.Add(guest);
        await db.SaveChangesAsync(ct);
        return guest.Id;
    }
}

internal sealed record ListGuestsQuery(Guid EventId) : IRequest<Result<List<GuestResponse>>>;

internal sealed class ListGuestsHandler(PromotionsDbContext db, IEventAccess access) : IRequestHandler<ListGuestsQuery, Result<List<GuestResponse>>>
{
    public async Task<Result<List<GuestResponse>>> Handle(ListGuestsQuery request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ManagePromotions, ct);
        if (!allowed.IsSuccess) return allowed.Map();
        return await db.Guests.AsNoTracking().Where(g => g.EventId == request.EventId).OrderByDescending(g => g.CreatedAtUtc)
            .Select(g => new GuestResponse(g.Id, g.Name, g.Email, g.TypeName, g.Quantity, g.OrderId, g.CreatedAtUtc)).ToListAsync(ct);
    }
}

internal sealed class GuestEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/events/{eventId:guid}/guests", async (Guid eventId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListGuestsQuery(eventId), ct)).ToApiResult())
            .RequireAuthorization().Returns<List<GuestResponse>>()
            .WithName("ListGuests").WithTags("Promotions").WithSummary("The guest list");

        app.MapPost("/events/{eventId:guid}/guests", async (Guid eventId, GuestRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new AddGuestCommand(eventId, body.Name, body.Email, body.TicketTypeId, body.Quantity), ct)).ToApiResult())
            .RequireAuthorization().Returns<Guid>().ProducesProblem(409)
            .WithName("AddGuest").WithTags("Promotions").WithSummary("Send free tickets. They come out of the same seats");
    }
}
