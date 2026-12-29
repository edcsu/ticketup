using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using TicketUp.Documents;
using TicketUp.Documents.Endpoints;
using TicketUp.Documents.Storage;
using TicketUp.Organizers.Contracts;
using TicketUp.Tests.Support;
using Xunit;

namespace TicketUp.Tests;

internal static class Files
{
    public static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\nHello");
    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    public static MultipartFormDataContent Form(byte[] content, string name, string visibility)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/x-msdownload"); // We never trust this.
        return new MultipartFormDataContent { { file, "file", name }, { new StringContent(visibility), "visibility" } };
    }

    public static Task<HttpResponseMessage> TryUploadAsync(this Person person, Guid eventId, byte[] content, string name = "plan.pdf", string visibility = "TicketHolders")
        => person.Client.PostAsync($"/api/v1/events/{eventId}/documents", Form(content, name, visibility));

    public static async Task<DocumentResponse> UploadAsync(this Person person, Guid eventId, byte[] content, string name = "plan.pdf", string visibility = "TicketHolders")
        => await (await person.TryUploadAsync(eventId, content, name, visibility)).ReadAsync<DocumentResponse>();
}

public class DocumentTests(TestApp app) : IClassFixture<TestApp>
{
    private async Task<(Person Owner, Guid Organizer, Guid EventId, Guid Type)> SetUpAsync()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var eventId = await app.NewEventAsync(owner, organizer);
        return (owner, organizer, eventId, await owner.AddTypeAsync(eventId, price: 0));
    }

    private static Task<HttpResponseMessage> DownloadAsync(Person person, Guid id) => person.Client.GetAsync($"/api/v1/documents/{id}/download");

    [Fact]
    public async Task Only_the_right_people_can_open_a_file()
    {
        var (owner, organizer, eventId, type) = await SetUpAsync();
        var (holder, stranger) = (await app.NewPersonAsync(), await app.NewPersonAsync());
        var gate = await app.NewTeamMemberAsync(owner, organizer, OrganizerRole.GateStaff, eventId);
        var (otherOwner, _, _, _) = await SetUpAsync();
        var order = await holder.GetFreeAsync(eventId, type);

        var shared = await owner.UploadAsync(eventId, Files.Pdf);
        var secret = await owner.UploadAsync(eventId, Files.Pdf, "contract.pdf", "OrganizerOnly");
        shared.Sha256.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(Files.Pdf)));
        shared.ContentType.ShouldBe("application/pdf");

        var download = await DownloadAsync(holder, shared.Id);
        await download.ShouldBeAsync(200);
        (await download.Content.ReadAsByteArrayAsync()).ShouldBe(Files.Pdf);
        download.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        download.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);

        await (await DownloadAsync(holder, secret.Id)).ProblemAsync(404);
        foreach (var person in new[] { stranger, gate, otherOwner }) await (await DownloadAsync(person, shared.Id)).ProblemAsync(404);
        await (await app.CreateClient().GetAsync($"/api/v1/documents/{shared.Id}/download")).ProblemAsync(401);
        (await holder.Client.GetJsonAsync<List<DocumentResponse>>($"/api/v1/events/{eventId}/documents")).Select(d => d.Id).ShouldBe([shared.Id]);
        (await owner.Client.GetJsonAsync<List<DocumentResponse>>($"/api/v1/events/{eventId}/documents")).Count.ShouldBe(2);

        // After a refund the ticket no longer opens anything.
        await (await owner.Client.PostAsJsonAsync($"/api/v1/orders/{order}/refund", new { reason = "Sick" })).ShouldBeAsync(204);
        await (await DownloadAsync(holder, shared.Id)).ProblemAsync(404);
        await (await stranger.TryUploadAsync(eventId, Files.Pdf)).ProblemAsync(404);
        await (await otherOwner.Client.DeleteAsync($"/api/v1/documents/{shared.Id}")).ProblemAsync(404);
    }

    [Fact]
    public async Task Bad_files_are_refused()
    {
        var (owner, _, eventId, _) = await SetUpAsync();
        await (await owner.TryUploadAsync(eventId, Encoding.ASCII.GetBytes("MZ program"), "invoice.pdf")).ProblemAsync(400);
        await (await owner.TryUploadAsync(eventId, Files.Pdf, "page.html")).ProblemAsync(400);
        await (await owner.TryUploadAsync(eventId, [])).ProblemAsync(400);
        await (await owner.TryUploadAsync(eventId, Files.Pdf, visibility: "Everyone")).ProblemAsync(400);
        await (await owner.TryUploadAsync(eventId, [.. Files.Pdf, .. new byte[10 * 1024 * 1024]])).ProblemAsync(413);
        (await owner.UploadAsync(eventId, Files.Pdf, "../../etc/plan.pdf")).Name.ShouldBe("plan.pdf");
    }

    [Fact]
    public async Task Deleting_leaves_no_bytes_but_keeps_the_audit_trail()
    {
        var (owner, _, eventId, _) = await SetUpAsync();
        var file = await owner.UploadAsync(eventId, Files.Pdf);
        (await app.QueryAsync<long>($"select count(*) from documents.stored_files where key like '%{file.Id}'")).ShouldBe(1);
        await (await owner.Client.DeleteAsync($"/api/v1/documents/{file.Id}")).ShouldBeAsync(204);
        (await app.QueryAsync<long>($"select count(*) from documents.stored_files where key like '%{file.Id}'")).ShouldBe(0);
        (await app.QueryAsync<long>($"select count(*) from documents.documents where id = '{file.Id}'")).ShouldBe(0);
        (await app.QueryAsync<long>($"select count(*) from audit.audit_trails where primary_key = '{file.Id}' and trail_type = 'Delete'")).ShouldBe(1);
        await (await DownloadAsync(owner, file.Id)).ProblemAsync(404);
    }

    [Fact]
    public async Task A_new_cover_replaces_the_old_one()
    {
        var (owner, _, eventId, _) = await SetUpAsync();
        async Task<DocumentResponse> CoverAsync() => await (await owner.Client.PutAsync($"/api/v1/events/{eventId}/cover", Files.Form(Files.Png, "a.png", "Everyone"))).ReadAsync<DocumentResponse>();
        var first = await CoverAsync();
        var second = await CoverAsync();
        await (await app.CreateClient().GetAsync($"/api/v1/covers/{first.Id}")).ProblemAsync(404);
        (await app.CreateClient().GetAsync($"/api/v1/covers/{second.Id}")).Content.Headers.ContentType!.MediaType.ShouldBe("image/png");
        await (await owner.Client.PutAsync($"/api/v1/events/{eventId}/cover", Files.Form(Files.Pdf, "a.pdf", "Everyone"))).ProblemAsync(400);
    }
}

/// <summary>The cleaner runs nonstop here, so it gets every chance to trip over someone else's delete.</summary>
public class BusyCleanerTests(BusyCleanerTests.BusyApp app) : IClassFixture<BusyCleanerTests.BusyApp>
{
    public class BusyApp : TestApp
    {
        public BusyApp() => Settings["Storage:CleanupMilliseconds"] = "1";
    }

    [Fact]
    public async Task Replacing_a_cover_never_clashes_with_the_cleaner()
    {
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        for (var i = 0; i < 40; i++)
            await (await owner.Client.PutAsync($"/api/v1/events/{eventId}/cover", Files.Form(Files.Png, "a.png", "Everyone"))).ReadAsync<DocumentResponse>();
        (await app.QueryAsync<long>($"select count(*) from documents.documents where event_id = '{eventId}'")).ShouldBe(1);
    }
}

public class BrokenStorageTests(BrokenStorageTests.BrokenApp app) : IClassFixture<BrokenStorageTests.BrokenApp>
{
    public class BrokenApp : TestApp
    {
        internal FlakyStorage Storage { get; } = new();
        public BrokenApp() => Settings["Storage:Provider"] = "Flaky";
        protected override void ConfigureTestServices(IServiceCollection services) => services.AddSingleton<IFileStorage>(Storage);
    }

    internal sealed class FlakyStorage : IFileStorage
    {
        public Dictionary<string, byte[]> Kept { get; } = [];
        public bool Down { get; set; }
        public string Name => "Flaky";
        private void Check() { if (Down) throw new IOException("Storage is down."); }
        public Task SaveAsync(string key, byte[] content, string contentType, CancellationToken ct) { Kept[key] = content; Check(); return Task.CompletedTask; }
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream?>(Kept.TryGetValue(key, out var c) ? new MemoryStream(c) : null);
        public Task DeleteAsync(string key, CancellationToken ct) { Check(); Kept.Remove(key); return Task.CompletedTask; }
    }

    [Fact]
    public async Task Files_are_cleaned_up_once_storage_is_back()
    {
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        var file = await owner.UploadAsync(eventId, Files.Pdf);

        app.Storage.Down = true;
        await (await owner.TryUploadAsync(eventId, Files.Pdf)).ProblemAsync(500); // The bytes got there, but we never heard back.
        await (await owner.Client.DeleteAsync($"/api/v1/documents/{file.Id}")).ShouldBeAsync(204);
        (await owner.Client.GetJsonAsync<List<DocumentResponse>>($"/api/v1/events/{eventId}/documents")).ShouldBeEmpty();
        app.Storage.Kept.Count.ShouldBe(2);

        app.Storage.Down = false;
        app.Clock.Advance(TimeSpan.FromHours(2));
        await Wait.UntilAsync(() => Task.FromResult(app.Storage.Kept.Count == 0), "the leftovers to be removed");
    }
}

/// <summary>The same check for each outside storage. They run when you point these variables at a server.</summary>
public class OutsideStorageTests
{
    private static async Task RoundTripAsync(IFileStorage storage)
    {
        var key = $"events/{Guid.NewGuid()}/{Guid.NewGuid()}";
        var content = RandomNumberGenerator.GetBytes(300_000);
        await storage.SaveAsync(key, content, "application/pdf", default);
        await using (var stream = await storage.OpenReadAsync(key, default))
        {
            using var copy = new MemoryStream();
            await stream!.CopyToAsync(copy);
            copy.ToArray().ShouldBe(content);
        }
        await storage.DeleteAsync(key, default);
        (await storage.OpenReadAsync(key, default)).ShouldBeNull();
        await storage.DeleteAsync(key, default); // Again is fine.
    }

    [Fact]
    public async Task S3_works()
    {
        var url = Environment.GetEnvironmentVariable("TEST_S3_URL");
        Assert.SkipWhen(url is null, "Set TEST_S3_URL, TEST_S3_KEY and TEST_S3_SECRET to run this.");
        using var storage = new S3FileStorage(new S3Settings
        {
            Url = url, Bucket = $"test-{Guid.NewGuid():N}", CreateBucket = true,
            AccessKey = Environment.GetEnvironmentVariable("TEST_S3_KEY")!, SecretKey = Environment.GetEnvironmentVariable("TEST_S3_SECRET")!
        });
        await RoundTripAsync(storage);
    }

    [Fact]
    public async Task Azure_works()
    {
        var connection = Environment.GetEnvironmentVariable("TEST_AZURE_CONNECTION");
        Assert.SkipWhen(connection is null, "Set TEST_AZURE_CONNECTION to run this.");
        await RoundTripAsync(new AzureBlobFileStorage(new AzureSettings { ConnectionString = connection!, Container = $"test-{Guid.NewGuid():N}", CreateContainer = true }));
    }
}
