using MediatR;
using TicketUp.Events.Contracts;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Outbox;
using TicketUp.Ticketing.Contracts;

namespace TicketUp.Notifications.Handlers;

/// <summary>Small helpers the ticket messages share.</summary>
internal sealed class EventLookup(ISender sender, LocalTime time)
{
    public async Task<EventInfo> GetAsync(Guid eventId, CancellationToken ct) => (await sender.Send(new GetEventsQuery([eventId]), ct))[eventId];
    public string When(DateTime utc) => time.ToLocal(utc).ToString("ddd d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed class SendTickets(NotificationsDbContext db, Postbox postbox, EventLookup events) : InboxHandler<OrderCompleted, NotificationsDbContext>(db)
{
    protected override async Task HandleAsync(OrderCompleted e, CancellationToken ct)
    {
        var info = await events.GetAsync(e.EventId, ct);
        var count = e.Lines.Sum(l => l.Quantity);
        var tickets = count == 1 ? "ticket" : "tickets";
        Letter Write(string name)
        {
            var letter = new Letter($"Your {tickets} for {info.Name}")
                .Say($"Hi {name}, your {tickets} for {info.Name} {(count == 1 ? "is" : "are")} ready.")
                .Say($"{events.When(info.StartsAtUtc)} at {info.Venue}")
                .Say(string.Join(", ", e.Lines.Select(l => $"{l.Quantity} x {l.TypeName}")));
            if (e.Total > 0) letter.Say($"Paid: {Money.Format(e.Total, e.Currency)}. Order {e.Reference}.");
            return e.BuyerId is null
                ? letter.Say($"Create an account with {e.BuyerEmail} and confirm it. Your {tickets} will be waiting there.").Button("Create account", postbox.Link("/register"))
                : letter.Button($"See your {tickets}", postbox.Link($"/orders/{e.OrderId}"));
        }

        if (e.BuyerId is { } buyer) await postbox.TellAsync([buyer], u => Write(u.Name), $"TicketUp: your {tickets} for {info.Name} {(count == 1 ? "is" : "are")} ready. {postbox.Link("/tickets")}", ct);
        else postbox.Email(e.BuyerEmail, Write(e.BuyerName));
    }
}

internal sealed class SendWaitingListOffer(NotificationsDbContext db, Postbox postbox, EventLookup events) : InboxHandler<WaitingListOffer, NotificationsDbContext>(db)
{
    protected override async Task HandleAsync(WaitingListOffer e, CancellationToken ct)
    {
        var info = await events.GetAsync(e.EventId, ct);
        var what = $"{e.Quantity} x {e.TypeName}";
        var until = events.When(e.ExpiresAtUtc);
        await postbox.TellAsync([e.UserId], u => new Letter($"It's your turn for {info.Name}")
                .Say($"Hi {u.Name}, we are holding {what} for you.")
                .Say($"Please finish your order before {until}. After that, the next person gets them.")
                .Button("Get your tickets", postbox.Link($"/checkout/{e.OrderId}")),
            $"TicketUp: we hold {what} for {info.Name} until {until}. {postbox.Link($"/checkout/{e.OrderId}")}", ct);
    }
}

internal sealed class TellAboutNewPlans(NotificationsDbContext db, Postbox postbox, EventLookup events, ISender sender) : InboxHandler<EventSaved, NotificationsDbContext>(db)
{
    protected override async Task HandleAsync(EventSaved e, CancellationToken ct)
    {
        if (!e.PlansChanged) return;
        var info = await events.GetAsync(e.EventId, ct);
        var holders = await sender.Send(new GetTicketHoldersQuery(e.EventId), ct);
        Letter Write(string? name) => new Letter($"New details for {info.Name}")
            .Say($"Hi{(name is null ? "" : " " + name)}, the plans for {info.Name} have changed.")
            .Say($"It is now on {events.When(info.StartsAtUtc)} at {info.Venue}. Your ticket still works.")
            .Button("See the event", postbox.Link($"/events/{info.Id}"));

        await postbox.TellAsync(holders.UserIds, u => Write(u.Name), $"TicketUp: {info.Name} is now {events.When(info.StartsAtUtc)} at {info.Venue}. Your ticket still works.", ct);
        foreach (var email in holders.GuestEmails) postbox.Email(email, Write(null));
    }
}

internal sealed class TellAboutCancelledEvent(NotificationsDbContext db, Postbox postbox, EventLookup events) : InboxHandler<CancelledEventAudience, NotificationsDbContext>(db)
{
    protected override async Task HandleAsync(CancelledEventAudience e, CancellationToken ct)
    {
        var info = await events.GetAsync(e.EventId, ct);
        var subject = $"{info.Name} was cancelled";
        await postbox.TellAsync(e.HolderIds, u => new Letter(subject)
                .Say($"Hi {u.Name}, sorry, {info.Name} was cancelled.")
                .Say("If you paid, you will get all your money back. You don't need to do anything.")
                .Button("See your orders", postbox.Link("/orders")),
            $"TicketUp: {info.Name} was cancelled. If you paid, your money is on its way back.", ct);
        foreach (var email in e.GuestEmails) postbox.Email(email, new Letter(subject).Say($"Hi, sorry, {info.Name} was cancelled."));
        await postbox.TellAsync([.. e.WaitingIds.Except(e.HolderIds)], u => new Letter(subject)
            .Say($"Hi {u.Name}, {info.Name} was cancelled, so its waiting list is closed."), null, ct);
    }
}
