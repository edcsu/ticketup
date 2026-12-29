using MediatR;
using TicketUp.Organizers.Contracts;
using TicketUp.Payments.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Outbox;
using TicketUp.Ticketing.Contracts;
using TicketUp.Users.Contracts;

namespace TicketUp.Notifications.Handlers;

internal sealed class SendRefundNews(NotificationsDbContext db, Postbox postbox, EventLookup events, ISender sender) : InboxHandler<RefundFinished, NotificationsDbContext>(db)
{
    protected override async Task HandleAsync(RefundFinished e, CancellationToken ct)
    {
        var order = (await sender.Send(new GetOrderBuyersQuery([e.OrderId]), ct))[e.OrderId];
        if (order.BuyerId is not { } buyer) return;
        var info = await events.GetAsync(order.EventId, ct);
        var amount = Money.Format(e.Amount, e.Currency);
        await postbox.TellAsync([buyer], u => new Letter($"Your refund for {info.Name}")
                .Say($"Hi {u.Name}, we sent {amount} back to you for order {order.Reference}.")
                .Say("Depending on how you paid, it can take a few days to show up.")
                .Button("See your order", postbox.Link($"/orders/{e.OrderId}")),
            $"TicketUp: we sent {amount} back to you for {info.Name}. Order {order.Reference}.", ct);
    }
}

internal sealed class WarnAboutPayoutDetails(NotificationsDbContext db, Postbox postbox, ISender sender) : InboxHandler<PayoutDetailsChanged, NotificationsDbContext>(db)
{
    protected override async Task HandleAsync(PayoutDetailsChanged e, CancellationToken ct)
    {
        var organizer = (await sender.Send(new GetOrganizersQuery([e.OrganizerId]), ct))[e.OrganizerId];
        var who = (await sender.Send(new GetUsersQuery([e.ChangedById]), ct)).GetValueOrDefault(e.ChangedById)?.Name ?? "Someone";
        var owners = await sender.Send(new GetTeamQuery(e.OrganizerId, OrganizerRole.Owner), ct);
        await postbox.TellAsync(owners, u => new Letter($"Payout details changed for {organizer.Name}")
                .Say($"Hi {u.Name}, {who} changed where payouts for {organizer.Name} are sent.")
                .Say("If you didn't expect this, check the details and contact us right away.")
                .Button("Check the details", postbox.Link("/organizer/money")),
            $"TicketUp: payout details for {organizer.Name} were changed by {who}. Not expected? Check them now.", ct);
    }
}

internal sealed class SendPayoutNews(NotificationsDbContext db, Postbox postbox, ISender sender) : InboxHandler<PayoutRecorded, NotificationsDbContext>(db)
{
    protected override async Task HandleAsync(PayoutRecorded e, CancellationToken ct)
    {
        var organizer = (await sender.Send(new GetOrganizersQuery([e.OrganizerId]), ct))[e.OrganizerId];
        var team = await sender.Send(new GetTeamQuery(e.OrganizerId, OrganizerRole.Owner, OrganizerRole.Finance), ct);
        var amount = Money.Format(e.Amount, e.Currency);
        await postbox.TellAsync(team, u => new Letter($"{amount} is on its way")
            .Say($"Hi {u.Name}, we sent {amount} to {organizer.Name}. Reference: {e.Reference}.")
            .Button("See payouts", postbox.Link("/organizer/money")), $"TicketUp: we sent {amount} to {organizer.Name}. Reference {e.Reference}.", ct);
    }
}
