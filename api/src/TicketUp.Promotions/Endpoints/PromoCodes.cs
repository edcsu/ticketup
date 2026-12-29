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

/// <param name="Value">A percentage from 1 to 100, or an amount off the order in the smallest unit.</param>
public sealed record PromoCodeRequest(
    string Code, DiscountKind Kind, long Value, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, int? MaxUses, int? MaxUsesPerPerson, List<Guid>? TicketTypeIds, bool Active = true);

public sealed record PromoCodeResponse(
    Guid Id, string Code, DiscountKind Kind, long Value, DateTime? StartsAtUtc, DateTime? EndsAtUtc, int? MaxUses, int? MaxUsesPerPerson,
    List<Guid> TicketTypeIds, bool Active, int Used, int Reserved);

internal sealed record ListPromoCodesQuery(Guid EventId) : IRequest<Result<List<PromoCodeResponse>>>;

internal sealed class ListPromoCodesHandler(PromotionsDbContext db, IEventAccess access, TimeProvider clock) : IRequestHandler<ListPromoCodesQuery, Result<List<PromoCodeResponse>>>
{
    public async Task<Result<List<PromoCodeResponse>>> Handle(ListPromoCodesQuery request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ManagePromotions, ct);
        if (!allowed.IsSuccess) return allowed.Map();
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.Codes.AsNoTracking().Where(c => c.EventId == request.EventId).OrderByDescending(c => c.CreatedAtUtc)
            .Select(c => new PromoCodeResponse(c.Id, c.Code, c.Kind, c.Value, c.StartsAtUtc, c.EndsAtUtc, c.MaxUses, c.MaxUsesPerPerson, c.TicketTypeIds, c.Active,
                db.Uses.Count(u => u.PromoCodeId == c.Id && u.Status == UseStatus.Used),
                db.Uses.Count(u => u.PromoCodeId == c.Id && u.Status == UseStatus.Reserved && u.ExpiresAtUtc > now))).ToListAsync(ct);
    }
}

/// <param name="Id">Empty to add a new code.</param>
internal sealed record SavePromoCodeCommand(Guid EventId, Guid? Id, PromoCodeRequest Details) : IRequest<Result<Guid>>;

internal sealed class SavePromoCodeValidator : AbstractValidator<SavePromoCodeCommand>
{
    public SavePromoCodeValidator() => RuleFor(x => x.Details).ChildRules(d =>
    {
        d.RuleFor(x => x.Code).NotEmpty().Matches("^[A-Za-z0-9-]{3,30}$").WithMessage("Use 3 to 30 letters, numbers or dashes.");
        d.RuleFor(x => x.Kind).IsInEnum();
        d.RuleFor(x => x.Value).InclusiveBetween(1, 100).When(x => x.Kind == DiscountKind.Percent).WithMessage("Pick a percentage from 1 to 100.");
        d.RuleFor(x => x.Value).InclusiveBetween(1, 1_000_000_000).When(x => x.Kind == DiscountKind.Amount);
        d.RuleFor(x => x.MaxUses).GreaterThan(0);
        d.RuleFor(x => x.MaxUsesPerPerson).GreaterThan(0);
        d.RuleFor(x => x.EndsAt).GreaterThan(x => x.StartsAt).When(x => x.StartsAt is not null && x.EndsAt is not null).WithMessage("The end must be after the start.");
    }).OverridePropertyName("");
}

internal sealed class SavePromoCodeHandler(PromotionsDbContext db, IEventAccess access, ISender sender) : IRequestHandler<SavePromoCodeCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(SavePromoCodeCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ManagePromotions, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var details = request.Details;
        var text = details.Code.Trim().ToUpperInvariant();
        if (await db.Codes.AnyAsync(c => c.EventId == request.EventId && c.Code == text && c.Id != request.Id, ct))
            return Result.Invalid(ResultMapping.Error("code", "This event already has that code."));
        var types = (await sender.Send(new GetTicketTypesQuery(request.EventId), ct)).Select(t => t.Id).ToHashSet();
        if (details.TicketTypeIds?.Any(id => !types.Contains(id)) == true)
            return Result.Invalid(ResultMapping.Error("ticketTypeIds", "Pick ticket types from this event."));

        var code = request.Id is { } id ? await db.Codes.FirstOrDefaultAsync(c => c.Id == id && c.EventId == request.EventId, ct) : new PromoCode { EventId = request.EventId, Code = text };
        if (code is null) return Result.NotFound();
        if (request.Id is null) db.Codes.Add(code);

        code.Code = text;
        code.Kind = details.Kind;
        code.Value = details.Value;
        code.StartsAtUtc = details.StartsAt?.UtcDateTime;
        code.EndsAtUtc = details.EndsAt?.UtcDateTime;
        code.MaxUses = details.MaxUses;
        code.MaxUsesPerPerson = details.MaxUsesPerPerson;
        code.TicketTypeIds = details.TicketTypeIds?.Distinct().ToList() ?? [];
        code.Active = details.Active;
        await db.SaveChangesAsync(ct);
        return code.Id;
    }
}

internal sealed class PromoCodeEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/events/{eventId:guid}/promo-codes", async (Guid eventId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListPromoCodesQuery(eventId), ct)).ToApiResult())
            .RequireAuthorization().Returns<List<PromoCodeResponse>>()
            .WithName("ListPromoCodes").WithTags("Promotions").WithSummary("Promo codes and how often they were used");

        app.MapPost("/events/{eventId:guid}/promo-codes", async (Guid eventId, PromoCodeRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new SavePromoCodeCommand(eventId, null, body), ct)).ToApiResult())
            .RequireAuthorization().Returns<Guid>()
            .WithName("AddPromoCode").WithTags("Promotions").WithSummary("Add a promo code");

        app.MapPut("/events/{eventId:guid}/promo-codes/{codeId:guid}", async (Guid eventId, Guid codeId, PromoCodeRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new SavePromoCodeCommand(eventId, codeId, body), ct)).ToApiResult())
            .RequireAuthorization().Returns<Guid>()
            .WithName("UpdatePromoCode").WithTags("Promotions").WithSummary("Change a promo code, or switch it off");
    }
}
