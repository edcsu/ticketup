using Ardalis.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;
using TicketUp.SharedKernel.Http;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace TicketUp.Exports;

/// <summary>Turns rows into a PDF, Excel or CSV download.</summary>
public sealed class Exporter(
    FeatureChecker features, IExportLog log, LocalTime time, TimeProvider clock, IConfiguration config)
{
    private const string ExcelType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <param name="about">What the export covers, such as an event ID. It goes in the audit trail.</param>
    public async Task<HttpResult> CreateAsync<T>(
        string? format, ExportTable<T> table, IAsyncEnumerable<T> rows, string? about, CancellationToken ct)
    {
        format = (format ?? "csv").ToLowerInvariant();
        var flag = format switch
        {
            "pdf" => Features.ExportPdf,
            "xlsx" => Features.ExportExcel,
            "csv" => Features.ExportCsv,
            _ => null
        };
        if (flag is null)
            return Result.Invalid(ResultMapping.Error("format", "Pick pdf, xlsx or csv.")).ToApiResult();
        if (!await features.IsOnAsync(flag, ct))
            return Result.Unavailable("This export format is switched off right now.").ToApiResult();

        var now = clock.GetUtcNow().UtcDateTime;
        var fileName = $"{table.Name}-{time.DayOf(now):yyyy-MM-dd}.{format}";

        if (format == "pdf")
        {
            // A PDF is built in memory, so we stop early instead of running out of it.
            var limit = config.GetValue("Exports:PdfMaxRows", 5000);
            List<T> all = [];
            await foreach (var row in rows.WithCancellation(ct))
            {
                if (all.Count == limit)
                    return Result.Invalid(ResultMapping.Error("format",
                        $"This has more than {limit:N0} rows, which is too many for a PDF. Try Excel instead.")).ToApiResult();
                all.Add(row);
            }

            await log.RecordAsync(table.Name, format, about, ct);
            return Results.File(PdfWriter.Write(table, all, time, now), "application/pdf", fileName);
        }

        await log.RecordAsync(table.Name, format, about, ct);
        return format == "xlsx"
            ? Results.Stream(s => ExcelWriter.WriteAsync(s, table, rows, time, ct), ExcelType, fileName)
            : Results.Stream(s => CsvFileWriter.WriteAsync(s, table, rows, time, ct), "text/csv; charset=utf-8", fileName);
    }
}

public static class ExportSetup
{
    public static IServiceCollection AddExports(this IServiceCollection services) => services.AddScoped<Exporter>();

    /// <summary>Applies the export rate limit and describes the possible files.</summary>
    public static RouteHandlerBuilder IsExport(this RouteHandlerBuilder b) => b
        .RequireRateLimiting(RateLimits.Export)
        .Produces(200, contentType: "application/pdf", additionalContentTypes:
            ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "text/csv"])
        .ProducesProblem(400).ProducesProblem(404).ProducesProblem(503);
}
