using Ardalis.Result;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.Events.Contracts;
using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;
using TicketUp.SharedKernel.Http;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Documents.Endpoints;

public sealed record DocumentResponse(Guid Id, string Name, string ContentType, long Size, string Sha256, Visibility Visibility, DateTime UploadedAtUtc);
public sealed record VisibilityRequest(Visibility Visibility);

internal sealed record UploadDocumentCommand(Guid EventId, string FileName, byte[] Content, Visibility Visibility, bool IsCover) : IRequest<Result<DocumentResponse>>;

internal sealed class UploadDocumentHandler(DocumentsDbContext db, DocumentStore store, IEventAccess access, ICurrentUser user, ISender sender)
    : IRequestHandler<UploadDocumentCommand, Result<DocumentResponse>>
{
    public async Task<Result<DocumentResponse>> Handle(UploadDocumentCommand request, CancellationToken ct)
    {
        var allowed = await access.RequireAsync(request.EventId, Permission.ManageDocuments, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        // Some browsers send a whole path. Only the last part is the name.
        var name = Path.GetFileName(request.FileName.Replace('\\', '/')).Trim();
        if (name.Length is 0 or > 200) return Result.Invalid(ResultMapping.Error("file", "The file name must be between 1 and 200 letters."));
        if (request.Content.Length == 0) return Result.Invalid(ResultMapping.Error("file", "This file is empty."));
        if (FileTypes.Check(name, request.Content, request.IsCover) is not { } contentType)
            return Result.Invalid(ResultMapping.Error("file", $"We accept {FileTypes.Allowed(request.IsCover)}, and the content must match the name."));
        if (!request.IsCover && request.Visibility == Visibility.Everyone)
            return Result.Invalid(ResultMapping.Error("visibility", "Pick OrganizerOnly or TicketHolders."));

        var document = await store.SaveAsync(new EventDocument
        {
            EventId = request.EventId, IsCover = request.IsCover, Name = name, ContentType = contentType, Sha256 = "", Storage = "", StorageKey = "",
            Visibility = request.IsCover ? Visibility.Everyone : request.Visibility, UploadedById = user.RequiredId
        }, request.Content, ct);

        if (request.IsCover)
        {
            await sender.Send(new SetEventCoverCommand(request.EventId, document.Id), ct);
            foreach (var old in await db.Documents.Where(d => d.EventId == request.EventId && d.IsCover && d.Id != document.Id && d.State == FileState.Ready).ToListAsync(ct))
                await store.DeleteAsync(old, ct);
        }
        return document.ToResponse();
    }
}

internal sealed record DeleteDocumentCommand(Guid DocumentId) : IRequest<Result>;

internal sealed class DeleteDocumentHandler(DocumentsDbContext db, DocumentStore store, IEventAccess access, ISender sender) : IRequestHandler<DeleteDocumentCommand, Result>
{
    public async Task<Result> Handle(DeleteDocumentCommand request, CancellationToken ct)
    {
        var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == request.DocumentId && d.State == FileState.Ready, ct);
        if (document is null) return Result.NotFound();
        var allowed = await access.RequireAsync(document.EventId, Permission.ManageDocuments, ct);
        if (!allowed.IsSuccess) return allowed.Map();

        if (document.IsCover) await sender.Send(new SetEventCoverCommand(document.EventId, null), ct);
        await store.DeleteAsync(document, ct);
        return Result.Success();
    }
}

internal sealed record OpenedDocument(EventDocument Document, Stream Content);
internal sealed record OpenDocumentQuery(Guid DocumentId) : IRequest<Result<OpenedDocument>>;

internal sealed class OpenDocumentHandler(DocumentsDbContext db, DocumentStore store, IEventAccess access, ICurrentUser user, ISender sender) : IRequestHandler<OpenDocumentQuery, Result<OpenedDocument>>
{
    public async Task<Result<OpenedDocument>> Handle(OpenDocumentQuery request, CancellationToken ct)
    {
        var document = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == request.DocumentId && !d.IsCover && d.State == FileState.Ready, ct);
        if (document is null) return Result.NotFound();

        var mayOpen = (document.Visibility == Visibility.TicketHolders && await sender.Send(new HoldsTicketQuery(document.EventId, user.RequiredId), ct))
            || (await access.RequireAsync(document.EventId, Permission.ManageDocuments, ct)).IsSuccess;
        // "Not found" rather than "not allowed", so nobody learns the file exists.
        if (!mayOpen) return Result.NotFound();

        return await store.OpenAsync(document, ct) is { } content ? new OpenedDocument(document, content) : Result.NotFound();
    }
}

internal static class DocumentExtensions
{
    public static DocumentResponse ToResponse(this EventDocument d) => new(d.Id, d.Name, d.ContentType, d.Size, d.Sha256, d.Visibility, d.CreatedAtUtc);
}

internal sealed class DocumentEndpoints : IEndpoint
{
    private sealed record SizeLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;

    public void Map(IEndpointRouteBuilder app)
    {
        var maxBytes = app.ServiceProvider.GetRequiredService<IConfiguration>().GetValue("Storage:MaxMegabytes", 10) * 1024L * 1024;

        async Task<Microsoft.AspNetCore.Http.IResult> UploadAsync(Guid eventId, IFormFile file, Visibility visibility, bool isCover, ISender sender, CancellationToken ct)
        {
            if (file.Length > maxBytes) return Results.Problem($"Files can be up to {maxBytes / 1024 / 1024} MB.", statusCode: 413);
            using var content = new MemoryStream((int)file.Length);
            await file.CopyToAsync(content, ct);
            return (await sender.Send(new UploadDocumentCommand(eventId, file.FileName, content.ToArray(), visibility, isCover), ct)).ToApiResult();
        }

        // The form token isn't needed: every change already needs our own header, see WebSecurity.
        RouteHandlerBuilder AsUpload(RouteHandlerBuilder b) => b
            .RequireAuthorization().RequireRateLimiting(RateLimits.Upload).RequireFeature(Features.DocumentUpload).DisableAntiforgery()
            .WithMetadata(new SizeLimit(maxBytes + 64 * 1024)) // A little extra for the form around the file.
            .Returns<DocumentResponse>().ProducesProblem(413).WithTags("Documents");

        AsUpload(app.MapPost("/events/{eventId:guid}/documents", (Guid eventId, IFormFile file, [Microsoft.AspNetCore.Mvc.FromForm] Visibility visibility, ISender sender, CancellationToken ct) =>
                UploadAsync(eventId, file, visibility, false, sender, ct)))
            .WithName("UploadDocument").WithSummary("Add a file to an event");

        AsUpload(app.MapPut("/events/{eventId:guid}/cover", (Guid eventId, IFormFile file, ISender sender, CancellationToken ct) =>
                UploadAsync(eventId, file, Visibility.Everyone, true, sender, ct)))
            .WithName("UploadCover").WithSummary("Set the event's cover image");

        app.MapGet("/events/{eventId:guid}/documents", async (Guid eventId, DocumentsDbContext db, IEventAccess access, ICurrentUser user, ISender sender, CancellationToken ct) =>
            {
                var isTeam = (await access.RequireAsync(eventId, Permission.ManageDocuments, ct)).IsSuccess;
                if (!isTeam && !await sender.Send(new HoldsTicketQuery(eventId, user.RequiredId), ct)) return Result.NotFound().ToApiResult();
                var documents = await db.Documents.AsNoTracking()
                    .Where(d => d.EventId == eventId && !d.IsCover && d.State == FileState.Ready && (isTeam || d.Visibility == Visibility.TicketHolders))
                    .OrderBy(d => d.Name).ToListAsync(ct);
                return Results.Ok(documents.Select(d => d.ToResponse()).ToList());
            })
            .RequireAuthorization().Returns<List<DocumentResponse>>()
            .WithName("ListDocuments").WithTags("Documents").WithSummary("Files you may open for this event");

        app.MapGet("/documents/{documentId:guid}/download", async (Guid documentId, ISender sender, HttpContext http, CancellationToken ct) =>
            {
                var opened = await sender.Send(new OpenDocumentQuery(documentId), ct);
                if (!opened.IsSuccess) return opened.ToApiResult();
                http.Response.Headers.CacheControl = "private, no-store";
                // Giving a file name makes browsers save it instead of opening it on our site.
                return Results.Stream(opened.Value.Content, opened.Value.Document.ContentType, opened.Value.Document.Name);
            })
            .RequireAuthorization().Produces(200, contentType: "application/octet-stream").ProducesProblem(404)
            .WithName("DownloadDocument").WithTags("Documents").WithSummary("Download a file");

        app.MapPut("/documents/{documentId:guid}/visibility", async (Guid documentId, VisibilityRequest body, DocumentsDbContext db, IEventAccess access, CancellationToken ct) =>
            {
                var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId && !d.IsCover && d.State == FileState.Ready, ct);
                if (document is null) return Result.NotFound().ToApiResult();
                var allowed = await access.RequireAsync(document.EventId, Permission.ManageDocuments, ct);
                if (!allowed.IsSuccess) return allowed.ToApiResult();
                if (body.Visibility is not (Visibility.OrganizerOnly or Visibility.TicketHolders))
                    return Result.Invalid(ResultMapping.Error("visibility", "Pick OrganizerOnly or TicketHolders.")).ToApiResult();
                document.Visibility = body.Visibility;
                await db.SaveChangesAsync(ct);
                return Results.NoContent();
            })
            .RequireAuthorization().ReturnsNothing()
            .WithName("SetDocumentVisibility").WithTags("Documents").WithSummary("Choose who can open a file");

        app.MapDelete("/documents/{documentId:guid}", async (Guid documentId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new DeleteDocumentCommand(documentId), ct)).ToApiResult())
            .RequireAuthorization().ReturnsNothing()
            .WithName("DeleteDocument").WithTags("Documents").WithSummary("Delete a file for good");

        app.MapGet("/covers/{documentId:guid}", async (Guid documentId, DocumentsDbContext db, DocumentStore store, HttpContext http, CancellationToken ct) =>
            {
                var cover = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId && d.IsCover && d.State == FileState.Ready, ct);
                if (cover is null || await store.OpenAsync(cover, ct) is not { } content) return Result.NotFound().ToApiResult();
                // A new cover gets a new ID, so browsers can keep this one for a long time.
                http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                return Results.Stream(content, cover.ContentType);
            })
            .Produces(200, contentType: "image/png", additionalContentTypes: ["image/jpeg", "image/webp"]).ProducesProblem(404)
            .WithName("GetCover").WithTags("Documents").WithSummary("An event's cover image");
    }
}
