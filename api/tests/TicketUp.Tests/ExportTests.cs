using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using NetPdf;
using Shouldly;
using TicketUp.Exports;
using TicketUp.SharedKernel;
using TicketUp.Tests.Support;
using Xunit;

namespace TicketUp.Tests;

public class ExportWriterTests
{
    private sealed record Sale(string Buyer, long Count, decimal Amount, DateTime At);

    private static readonly LocalTime Time = new(new ConfigurationBuilder().Build());

    private static readonly ExportTable<Sale> Table = new("sales", "Sales",
    [
        new("Buyer", s => s.Buyer, 2), new("Count", s => s.Count), new("Amount", s => s.Amount), new("Currency", _ => "KES"), new("When", s => s.At)
    ]);

    private static readonly Sale[] Sales =
    [
        new("=1+1", 2, 1500.50m, new DateTime(2026, 5, 1, 22, 30, 0, DateTimeKind.Utc)),
        new("Zoë, \"Z\"", 1, 250m, new DateTime(2026, 5, 2, 9, 0, 0, DateTimeKind.Utc))
    ];

    [Fact]
    public async Task Csv_keeps_text_as_text_and_uses_local_time()
    {
        using var stream = new MemoryStream();
        await CsvFileWriter.WriteAsync(stream, Table, Sales.ToAsyncEnumerable(), Time, default);
        var lines = Encoding.UTF8.GetString(stream.ToArray()).TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();

        lines[0].ShouldBe("Buyer,Count,Amount,Currency,When");
        lines[1].ShouldNotStartWith("=");
        lines[1].ShouldNotStartWith("\"=");
        lines[1].ShouldContain("1500.50,KES,2026-05-02 01:30");
        lines[2].ShouldBe("\"Zoë, \"\"Z\"\"\",1,250,KES,2026-05-02 12:00");
    }

    [Fact]
    public async Task Excel_has_real_numbers_and_no_formulas()
    {
        using var stream = new MemoryStream();
        await ExcelWriter.WriteAsync(stream, Table, Sales.ToAsyncEnumerable(), Time, default);
        stream.Position = 0;
        using var zip = new ZipArchive(stream);
        var sheet = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var ns = sheet.Root!.Name.Namespace;

        sheet.Descendants(ns + "f").ShouldBeEmpty();
        var row = sheet.Descendants(ns + "row").ElementAt(1).Elements(ns + "c").ToList();
        row[0].Value.ShouldBe("=1+1");
        row[1].Value.ShouldBe("2");
        row[2].Value.ShouldBe("1500.5");
        row[2].Attribute("t")?.Value.ShouldNotBe("inlineStr");
    }

    [Fact]
    public void Pdf_has_every_row()
    {
        var bytes = PdfWriter.Write(Table, Sales, Time, DateTime.UtcNow);
        using var pdf = PdfFile.Open(new MemoryStream(bytes));
        var text = pdf.ExtractText();
        text.ShouldContain("=1+1");
        text.ShouldContain("1,500.50");
    }

    [Theory]
    [InlineData("csv")]
    [InlineData("xlsx")]
    public async Task A_big_export_does_not_fill_memory(string format)
    {
        static async IAsyncEnumerable<Sale> Many()
        {
            for (var i = 0; i < 100_000; i++)
            {
                if (i % 1000 == 0) await Task.Yield();
                yield return new Sale($"Buyer {i}", i, i * 1.5m, DateTime.UtcNow);
            }
        }

        var peak = 0L;
        var start = GC.GetTotalMemory(forceFullCollection: true);
        using var sink = new MeasuringStream(() => peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - start));
        if (format == "csv") await CsvFileWriter.WriteAsync(sink, Table, Many(), Time, default);
        else await ExcelWriter.WriteAsync(sink, Table, Many(), Time, default);

        sink.Written.ShouldBeGreaterThan(1_000_000);
        peak.ShouldBeLessThan(30_000_000);
    }

    /// <summary>Throws the bytes away, and checks memory a few times along the way. Refuses blocking writes like Kestrel does.</summary>
    private sealed class MeasuringStream(Action measure) : Stream
    {
        private long _nextCheck = 500_000;
        public long Written { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Blocking write.");
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            Written += buffer.Length;
            if (Written > _nextCheck) { measure(); _nextCheck += 500_000; }
            return ValueTask.CompletedTask;
        }
    }
}

public class ExportApiTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task The_audit_trail_exports_in_all_formats_and_each_export_is_logged()
    {
        var admin = await app.AdminAsync();
        foreach (var (format, type) in new[] { ("csv", "text/csv"), ("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"), ("pdf", "application/pdf") })
        {
            var response = await (await admin.Client.GetAsync($"/api/v1/admin/audit/export?format={format}")).ShouldBeAsync(200);
            response.Content.Headers.ContentType!.MediaType.ShouldBe(type);
            response.Content.Headers.ContentDisposition!.FileNameStar!.ShouldEndWith("." + format);
            (await response.Content.ReadAsByteArrayAsync()).Length.ShouldBeGreaterThan(100);
        }
        (await admin.Client.GetStringAsync("/api/v1/admin/audit?type=Export")).ShouldContain("\"total\":3");
        await (await admin.Client.GetAsync("/api/v1/admin/audit/export?format=doc")).ProblemAsync(400);
    }

    [Fact]
    public async Task A_switched_off_format_is_unavailable()
    {
        var admin = await app.AdminAsync();
        await (await admin.Client.PutAsJsonAsync("/api/v1/admin/features/Exports.Csv", new { state = "Off" })).ShouldBeAsync(200);
        await (await admin.Client.GetAsync("/api/v1/admin/audit/export?format=csv")).ProblemAsync(503);
        await (await admin.Client.PutAsJsonAsync("/api/v1/admin/features/Exports.Csv", new { state = "On" })).ShouldBeAsync(200);
    }
}
