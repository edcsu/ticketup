using System.Net.Http.Json;
using TicketUp.Payments;
using TicketUp.Payments.Endpoints;
using TicketUp.SharedKernel;
using TicketUp.Ticketing;
using TicketUp.Ticketing.Endpoints;

namespace TicketUp.Tests.Support;

public static class PaymentScenario
{
    public static Task<HttpResponseMessage> TryPayAsync(this Person buyer, Guid orderId, string method = "mock", string? phone = null)
        => buyer.Client.PostAsJsonAsync($"/api/v1/orders/{orderId}/payment", new { method, phone });

    public static async Task<PaymentResponse> StartPayingAsync(this Person buyer, Guid orderId) => await (await buyer.TryPayAsync(orderId)).ReadAsync<PaymentResponse>();

    public static async Task FinishAsync(this TestApp app, PaymentResponse payment, MockOutcome outcome, bool sendCallback = true)
    {
        var reference = await app.ReferenceAsync(payment);
        await (await app.CreateClient().PostAsJsonAsync($"/api/v1/dev/mock-payments/{reference}", new { outcome = outcome.ToString(), sendCallback })).ShouldBeAsync(204);
    }

    public static Task<string> ReferenceAsync(this TestApp app, PaymentResponse payment)
        => app.QueryAsync<string>($"select provider_reference from payments.payments where id = '{payment.Id}'");

    public static async Task<OrderResponse> BuyAsync(this TestApp app, Person buyer, Guid eventId, Guid type, int quantity = 1, MockOutcome outcome = MockOutcome.Approve)
    {
        var order = await buyer.HoldAsync(eventId, (type, quantity));
        await app.FinishAsync(await buyer.StartPayingAsync(order), outcome);
        await buyer.UntilStatusAsync(order, OrderStatus.Completed);
        return await buyer.OrderAsync(order);
    }

    public static async Task<Balance?> BalanceAsync(this Person owner, Guid organizerId, string currency = "UGX")
        => (await owner.Client.GetJsonAsync<List<Balance>>($"/api/v1/organizers/{organizerId}/balance")).FirstOrDefault(b => b.Currency == currency);

    public static Task UntilBalanceAsync(this Person owner, Guid organizerId, long total)
        => Wait.UntilAsync(async () => ((await owner.BalanceAsync(organizerId))?.Total ?? 0) == total, $"the balance to be {total}");

    public static async Task<RefundItem> UntilRefundAsync(this Person admin, Guid orderId, RefundStatus status)
    {
        RefundItem? found = null;
        await Wait.UntilAsync(async () =>
        {
            found = (await admin.Client.GetJsonAsync<PagedList<RefundItem>>("/api/v1/admin/refunds?pageSize=100")).Items.FirstOrDefault(r => r.OrderId == orderId && r.Status == status);
            return found is not null;
        }, $"a {status} refund");
        return found!;
    }
}
