using System.Net.Http.Json;
using Shouldly;
using TicketUp.CheckIn;
using TicketUp.CheckIn.Endpoints;
using TicketUp.Organizers.Contracts;
using TicketUp.Tests.Support;
using TicketUp.Ticketing.Endpoints;
using Xunit;

namespace TicketUp.Tests;

public class CheckInTests(TestApp app) : IClassFixture<TestApp>
{
    private static async Task<ScanResponse> ScanAsync(Person by, Guid eventId, string code, string gate = "Main")
        => await (await by.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/check-in", new { code, gate })).ReadAsync<ScanResponse>();

    [Fact]
    public async Task Gate_staff_scan_and_each_answer_is_clear()
    {
        var owner = await app.NewPersonAsync();
        var organizer = await owner.NewOrganizerAsync();
        var (eventId, otherId) = (await app.NewEventAsync(owner, organizer), await app.NewEventAsync(owner, organizer, "Other"));
        var type = await owner.AddTypeAsync(eventId, price: 0);
        var otherType = await owner.AddTypeAsync(otherId, price: 0);
        var buyer = await app.NewPersonAsync();
        var order = await buyer.GetFreeAsync(eventId, type, 3);
        await buyer.GetFreeAsync(otherId, otherType);
        var gate = await app.NewTeamMemberAsync(owner, organizer, OrganizerRole.GateStaff, eventId);

        var tickets = await buyer.Client.GetJsonAsync<List<TicketResponse>>("/api/v1/me/tickets");
        var mine = tickets.Where(t => t.EventId == eventId).ToList();

        // Two gates, same ticket, same moment. Try it with ten.
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => ScanAsync(gate, eventId, mine[0].Code!, $"Gate {i}")));
        results.Count(r => r.Result == ScanResult.Valid).ShouldBe(1);
        results.Count(r => r.Result == ScanResult.AlreadyUsed).ShouldBe(9);
        (await ScanAsync(gate, eventId, mine[0].Code!)).FirstGate.ShouldStartWith("Gate");

        var typed = mine[1].Code!.ToLowerInvariant();
        (await ScanAsync(gate, eventId, $"{typed[..4]}-{typed[4..8]} {typed[8..]}")).Result.ShouldBe(ScanResult.Valid);
        (await ScanAsync(gate, eventId, "NOPE")).Result.ShouldBe(ScanResult.NotFound);
        var wrong = await ScanAsync(gate, eventId, tickets.Single(t => t.EventId == otherId).Code!);
        wrong.Result.ShouldBe(ScanResult.WrongEvent);
        wrong.HolderName.ShouldBeNull();

        await (await owner.Client.PostAsJsonAsync($"/api/v1/orders/{order}/refund", new { ticketIds = new[] { mine[2].Id }, reason = "Sick" })).ShouldBeAsync(204);
        (await ScanAsync(gate, eventId, mine[2].Code!)).Result.ShouldBe(ScanResult.Refunded);

        // Only managers can undo, and gate staff can't open other events.
        await (await gate.Client.PostAsync($"/api/v1/events/{eventId}/check-in/{mine[1].Id}/undo", null)).ProblemAsync(403);
        await (await gate.Client.GetAsync($"/api/v1/events/{otherId}/check-in")).ProblemAsync(404);
        await (await gate.Client.GetAsync($"/api/v1/events/{eventId}/orders")).ProblemAsync(403);
        await (await owner.Client.PostAsync($"/api/v1/events/{eventId}/check-in/{mine[1].Id}/undo", null)).ShouldBeAsync(204);
        await (await owner.Client.PostAsync($"/api/v1/events/{eventId}/check-in/{mine[1].Id}/undo", null)).ProblemAsync(409);

        var summary = await gate.Client.GetJsonAsync<CheckInSummary>($"/api/v1/events/{eventId}/check-in");
        (summary.Sold, summary.CheckedIn, summary.CanUndo).ShouldBe((2, 1, false));
        summary.Gates.Sum(g => g.Count).ShouldBe(1);
        (await ScanAsync(gate, eventId, mine[1].Code!)).Result.ShouldBe(ScanResult.Valid);
    }

    [Fact]
    public async Task Tickets_download_as_pdf_for_their_holder_only()
    {
        var owner = await app.NewPersonAsync();
        var eventId = await app.NewEventAsync(owner, await owner.NewOrganizerAsync());
        var buyer = await app.NewPersonAsync("Zoë Ñandú");
        var order = await buyer.GetFreeAsync(eventId, await owner.AddTypeAsync(eventId, price: 0), 2);
        var pdf = await buyer.Client.GetByteArrayAsync($"/api/v1/orders/{order}/tickets/pdf");
        pdf[..5].ShouldBe("%PDF-"u8.ToArray());
        await (await owner.Client.GetAsync($"/api/v1/orders/{order}/tickets/pdf")).ProblemAsync(404);
        // Set this to keep a copy, so you can look at it and scan the codes.
        if (Environment.GetEnvironmentVariable("TEST_KEEP_PDF") is { } folder)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "tickets.pdf"), pdf);
            var codes = (await buyer.Client.GetJsonAsync<List<TicketResponse>>("/api/v1/me/tickets")).Select(t => t.Code!);
            await File.WriteAllLinesAsync(Path.Combine(folder, "codes.txt"), codes);
        }
    }
}
