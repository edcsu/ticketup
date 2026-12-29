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

namespace TicketUp.CheckIn.Endpoints;

/// <param name="Code">From the QR, or typed. Spaces and dashes are fine.</param>
public sealed record ScanRequest(string Code, string Gate);

/// <param name="FirstUsedAtUtc">For a ticket that was already used: when, and at which gate.</param>
public sealed record ScanResponse(ScanResult Result, Guid? TicketId, string? HolderName, string? TypeName, DateTime? FirstUsedAtUtc, string? FirstGate);
public sealed record ScanItem(Guid Id, Guid? TicketId, ScanResult Result, string? HolderName, string? TypeName, string Gate, DateTime AtUtc);
public sealed record GateCount(string Gate, int Count);
public sealed record CheckInSummary(string EventName, DateTime StartsAtUtc, int Sold, int CheckedIn, List<GateCount> Gates, List<ScanItem> Recent, bool CanUndo);

internal sealed record ScanTicketCommand(Guid EventId, string Code, string Gate) : IRequest<Result<ScanResponse>>;

internal sealed class ScanTicketValidator : AbstractValidator<ScanTicketCommand>
{
    public ScanTicketValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Gate).NotEmpty().MaximumLength(50);
    }
}

internal sealed class ScanTicketHandler(CheckInDbContext db, IEventAccess access, ISender sender, ICurrentUser user, ILiveUpdates live, TimeProvider clock)
    : IRequestHandler<ScanTicketCommand, Result<ScanResponse>>
{
    public async Task<Result<ScanResponse>> Handle(ScanTicketCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.CheckIn, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var code = request.Code.Replace(" ", "").Replace("-", "").Trim().ToUpperInvariant();
        var ticket = await sender.Send(new FindTicketQuery(code), ct);
        var result = ticket switch
        {
            null => ScanResult.NotFound,
            _ when ticket.EventId != request.EventId => ScanResult.WrongEvent,
            { Status: TicketStatus.Refunding or TicketStatus.Refunded or TicketStatus.Cancelled } => ScanResult.Refunded,
            // If two gates try at the same moment, only one of them gets true here.
            { Status: TicketStatus.Valid } when await sender.Send(new UseTicketCommand(ticket.Id), ct) => ScanResult.Valid,
            // It changed under us: used at another gate, or refunded just now.
            { Status: TicketStatus.Valid } => (await sender.Send(new FindTicketQuery(code), ct))?.Status == TicketStatus.Used ? ScanResult.AlreadyUsed : ScanResult.Refunded,
            _ => ScanResult.AlreadyUsed
        };

        // Don't show details from someone else's event.
        if (ticket?.EventId != request.EventId) ticket = null;
        var first = result == ScanResult.AlreadyUsed
            ? await db.Scans.AsNoTracking().Where(s => s.TicketId == ticket!.Id && s.Result == ScanResult.Valid).OrderByDescending(s => s.AtUtc).FirstOrDefaultAsync(ct)
            : null;

        db.Scans.Add(new Scan
        {
            EventId = request.EventId, TicketId = ticket?.Id, Result = result, HolderName = ticket?.HolderName, TypeName = ticket?.TypeName,
            Gate = request.Gate.Trim(), ById = user.RequiredId, AtUtc = clock.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync(ct);
        if (result == ScanResult.Valid) await live.EventChangedAsync(request.EventId);
        return new ScanResponse(result, ticket?.Id, ticket?.HolderName, ticket?.TypeName, first?.AtUtc, first?.Gate);
    }
}

internal sealed record UndoScanCommand(Guid EventId, Guid TicketId) : IRequest<Result>;

internal sealed class UndoScanHandler(CheckInDbContext db, IEventAccess access, ISender sender, ICurrentUser user, ILiveUpdates live, TimeProvider clock) : IRequestHandler<UndoScanCommand, Result>
{
    public async Task<Result> Handle(UndoScanCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.UndoCheckIn, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var last = await db.Scans.AsNoTracking().Where(s => s.TicketId == request.TicketId && s.EventId == request.EventId && s.Result == ScanResult.Valid)
            .OrderByDescending(s => s.AtUtc).FirstOrDefaultAsync(ct);
        if (last is null) return Result.NotFound();
        if (!await sender.Send(new UndoUseTicketCommand(request.TicketId), ct)) return Result.Conflict("This ticket isn't checked in.");

        db.Scans.Add(new Scan
        {
            EventId = request.EventId, TicketId = request.TicketId, Result = ScanResult.Undone, HolderName = last.HolderName, TypeName = last.TypeName,
            Gate = last.Gate, ById = user.RequiredId, AtUtc = clock.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync(ct);
        await live.EventChangedAsync(request.EventId);
        return Result.Success();
    }
}

internal sealed record GetCheckInSummaryQuery(Guid EventId) : IRequest<Result<CheckInSummary>>;

internal sealed class GetCheckInSummaryHandler(CheckInDbContext db, IEventAccess access, ISender sender) : IRequestHandler<GetCheckInSummaryQuery, Result<CheckInSummary>>
{
    public async Task<Result<CheckInSummary>> Handle(GetCheckInSummaryQuery request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.CheckIn, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        var counts = await sender.Send(new CountTicketsQuery(request.EventId), ct);
        // An undo takes one back off the gate that let them in.
        var gates = await db.Scans.Where(s => s.EventId == request.EventId && (s.Result == ScanResult.Valid || s.Result == ScanResult.Undone))
            .GroupBy(s => s.Gate).Select(g => new GateCount(g.Key, g.Sum(s => s.Result == ScanResult.Valid ? 1 : -1))).ToListAsync(ct);
        var recent = await db.Scans.AsNoTracking().Where(s => s.EventId == request.EventId).OrderByDescending(s => s.AtUtc).Take(20)
            .Select(s => new ScanItem(s.Id, s.TicketId, s.Result, s.HolderName, s.TypeName, s.Gate, s.AtUtc)).ToListAsync(ct);
        var canUndo = (await access.RequireAsync(request.EventId, Permission.UndoCheckIn, ct)).IsSuccess;
        return new CheckInSummary(allowed.Value.Name, allowed.Value.StartsAtUtc, counts.Sold, counts.Used, [.. gates.OrderBy(g => g.Gate)], recent, canUndo);
    }
}

internal sealed class CheckInEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/events/{eventId:guid}/check-in").RequireAuthorization().WithTags("Check-in");

        group.MapGet("/", async (Guid eventId, ISender sender, CancellationToken ct) => (await sender.Send(new GetCheckInSummaryQuery(eventId), ct)).ToApiResult())
            .Returns<CheckInSummary>().WithName("GetCheckIn").WithSummary("Live counts and the latest scans");

        group.MapPost("/", async (Guid eventId, ScanRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ScanTicketCommand(eventId, body.Code, body.Gate), ct)).ToApiResult())
            .Returns<ScanResponse>().WithName("ScanTicket").WithSummary("Check a ticket in. The answer says if they may enter");

        group.MapPost("/{ticketId:guid}/undo", async (Guid eventId, Guid ticketId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new UndoScanCommand(eventId, ticketId), ct)).ToApiResult())
            .ReturnsNothing().ProducesProblem(409).WithName("UndoCheckIn").WithSummary("Undo a check-in by mistake");
    }
}
