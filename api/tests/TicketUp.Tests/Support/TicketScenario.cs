using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TicketUp.Payments;
using TicketUp.Payments.Contracts;
using TicketUp.Ticketing;
using TicketUp.Ticketing.Endpoints;

namespace TicketUp.Tests.Support;

public static class TicketScenario
{
    public static async Task<Guid> AddTypeAsync(this Person owner, Guid eventId, string name = "Regular", long price = 20_000, int quantity = 100, int maxPerOrder = 10)
        => await (await owner.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/ticket-types", new { name, price, quantity, maxPerOrder })).ReadAsync<Guid>();

    public static Task<HttpResponseMessage> TryHoldAsync(this Person buyer, Guid eventId, params (Guid Type, int Quantity)[] items)
        => buyer.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/orders", new { items = items.Select(i => new { ticketTypeId = i.Type, quantity = i.Quantity }) });

    public static async Task<Guid> HoldAsync(this Person buyer, Guid eventId, params (Guid Type, int Quantity)[] items)
        => await (await buyer.TryHoldAsync(eventId, items)).ReadAsync<Guid>();

    public static Task<OrderResponse> OrderAsync(this Person person, Guid orderId) => person.Client.GetJsonAsync<OrderResponse>($"/api/v1/orders/{orderId}");
    public static Task<MyEventStatus> StatusAsync(this Person person, Guid eventId) => person.Client.GetJsonAsync<MyEventStatus>($"/api/v1/events/{eventId}/me");

    public static Task<HttpResponseMessage> TryJoinAsync(this Person person, Guid eventId, Guid type, int quantity = 1)
        => person.Client.PostAsJsonAsync($"/api/v1/events/{eventId}/waiting-list", new { ticketTypeId = type, quantity });

    public static async Task<Guid> GetFreeAsync(this Person buyer, Guid eventId, Guid type, int quantity = 1)
    {
        var order = await buyer.HoldAsync(eventId, (type, quantity));
        await (await buyer.Client.PostAsync($"/api/v1/orders/{order}/confirm", null)).ShouldBeAsync(204);
        return order;
    }

    /// <summary>Saves a finished payment for this order, as if the provider had just confirmed it.</summary>
    public static async Task MoneyArrivesAsync(this TestApp app, OrderResponse order)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        var reference = $"mock_{Guid.NewGuid():N}";
        db.MockCharges.Add(new MockCharge { Reference = reference, Amount = order.Total, Currency = order.Currency, Outcome = MockOutcome.Approve });
        var payment = new Payment
        {
            OrderId = order.Id, EventId = order.EventId, Provider = "Mock", Method = "mock", ProviderReference = reference,
            Amount = order.Total, Currency = order.Currency, Status = PaymentStatus.Succeeded, SucceededAtUtc = app.Clock.GetUtcNow().UtcDateTime
        };
        payment.Raise(new PaymentSucceeded(payment.Id, order.Id, order.Total, order.Currency));
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
    }

    public static Task UntilStatusAsync(this Person buyer, Guid orderId, OrderStatus status)
        => Wait.UntilAsync(async () => (await buyer.OrderAsync(orderId)).Status == status, $"order to be {status}");

    public static async Task<List<Person>> CrowdAsync(this TestApp app, int size)
        => [.. await Task.WhenAll(Enumerable.Range(0, size).Select(_ => app.NewPersonAsync()))];
}
