using System.Runtime.CompilerServices;
using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TicketUp.Exports;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Audit;
using TicketUp.SharedKernel.Http;
using TicketUp.Users.Contracts;

namespace TicketUp.Auditing.Endpoints;

public sealed record AuditResponse(
    Guid Id, DateTime DateUtc, TrailType Type, string Entity, string? EntityId, Guid? UserId, string? UserName,
    Dictionary<string, object?> OldValues, Dictionary<string, object?> NewValues, List<string> ChangedColumns);

/// <summary>The filters, shared by the list and the export.</summary>
internal sealed class AuditFilter
{
    public string? Entity { get; set; }
    public string? EntityId { get; set; }
    public Guid? UserId { get; set; }
    public TrailType? Type { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }

    public IQueryable<AuditTrail> Apply(IQueryable<AuditTrail> query)
    {
        if (!string.IsNullOrWhiteSpace(Entity)) query = query.Where(t => t.EntityName == Entity);
        if (!string.IsNullOrWhiteSpace(EntityId)) query = query.Where(t => t.PrimaryKey == EntityId);
        if (UserId is not null) query = query.Where(t => t.UserId == UserId);
        if (Type is not null) query = query.Where(t => t.TrailType == Type);
        if (From is not null) query = query.Where(t => t.DateUtc >= From.Value.ToUniversalTime());
        if (To is not null) query = query.Where(t => t.DateUtc < To.Value.ToUniversalTime());
        return query.OrderByDescending(t => t.DateUtc).ThenByDescending(t => t.Id);
    }
}

internal sealed record ListAuditQuery(AuditFilter Filter, int? Page, int? PageSize) : IRequest<Result<PagedList<AuditResponse>>>;

internal sealed class ListAuditHandler(AuditingDbContext db, ISender sender) : IRequestHandler<ListAuditQuery, Result<PagedList<AuditResponse>>>
{
    public async Task<Result<PagedList<AuditResponse>>> Handle(ListAuditQuery request, CancellationToken ct)
    {
        var page = await request.Filter.Apply(db.Trails.AsNoTracking()).ToPagedAsync(request.Page, request.PageSize, ct);
        var users = await sender.Send(new GetUsersQuery([.. page.Items.Select(t => t.UserId).OfType<Guid>().Distinct()]), ct);
        return new PagedList<AuditResponse>(
            [.. page.Items.Select(t => new AuditResponse(t.Id, t.DateUtc, t.TrailType, t.EntityName, t.PrimaryKey, t.UserId,
                t.UserId is { } id ? users.GetValueOrDefault(id)?.Name : "System", t.OldValues, t.NewValues, t.ChangedColumns))],
            page.Page, page.PageSize, page.Total);
    }
}

internal sealed class ListAudit : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/admin/audit", async ([AsParameters] AuditFilter filter, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ListAuditQuery(filter, page, pageSize), ct)).ToApiResult())
            .RequireAuthorization(Policies.Admin)
            .Returns<PagedList<AuditResponse>>()
            .WithName("ListAudit").WithTags("Admin").WithSummary("The audit trail");

        app.MapGet("/admin/audit/export", async ([AsParameters] AuditFilter filter, string? format, Exporter exporter, AuditingDbContext db, ISender sender, CancellationToken ct) =>
                await exporter.CreateAsync(format, Table, WithNames(filter.Apply(db.Trails.AsNoTracking()).AsAsyncEnumerable(), sender, ct), null, ct))
            .RequireAuthorization(Policies.Admin)
            .IsExport()
            .WithName("ExportAudit").WithTags("Admin").WithSummary("Download the audit trail");
    }

    private sealed record Row(AuditTrail Trail, string? User);

    private static readonly ExportTable<Row> Table = new("audit-trail", "Audit trail",
    [
        new("When", r => r.Trail.DateUtc, 1.2),
        new("Who", r => r.User, 1.2),
        new("Action", r => r.Trail.TrailType, 0.7),
        new("What", r => r.Trail.EntityName),
        new("ID", r => r.Trail.PrimaryKey, 2),
        new("Changed", r => string.Join(", ", r.Trail.ChangedColumns), 2)
    ]);

    /// <summary>Adds names as rows stream past, and remembers the ones already looked up.</summary>
    private static async IAsyncEnumerable<Row> WithNames(IAsyncEnumerable<AuditTrail> trails, ISender sender, [EnumeratorCancellation] CancellationToken ct)
    {
        Dictionary<Guid, string?> names = [];
        await foreach (var trail in trails.WithCancellation(ct))
        {
            if (trail.UserId is not { } id)
            {
                yield return new Row(trail, "System");
                continue;
            }
            if (!names.TryGetValue(id, out var name))
            {
                name = (await sender.Send(new GetUsersQuery([id]), ct)).GetValueOrDefault(id)?.Name;
                names[id] = name;
            }
            yield return new Row(trail, name);
        }
    }
}
