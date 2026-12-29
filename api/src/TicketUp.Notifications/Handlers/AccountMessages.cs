using TicketUp.Organizers.Contracts;
using TicketUp.SharedKernel.Outbox;
using TicketUp.Users.Contracts;

namespace TicketUp.Notifications.Handlers;

internal sealed class SendEmailConfirmation(NotificationsDbContext db, Postbox postbox) : InboxHandler<EmailConfirmationRequested, NotificationsDbContext>(db)
{
    protected override Task HandleAsync(EmailConfirmationRequested e, CancellationToken ct)
    {
        postbox.Email(e.Email, new Letter("Confirm your email")
            .Say($"Hi {e.Name}, welcome to TicketUp.")
            .Say("Please confirm this is your email address.")
            .Button("Confirm email", postbox.Link($"/confirm-email?userId={e.UserId}&token={Uri.EscapeDataString(e.Token)}")), sensitive: true);
        return Task.CompletedTask;
    }
}

internal sealed class SendPasswordReset(NotificationsDbContext db, Postbox postbox) : InboxHandler<PasswordResetRequested, NotificationsDbContext>(db)
{
    protected override Task HandleAsync(PasswordResetRequested e, CancellationToken ct)
    {
        postbox.Email(e.Email, new Letter("Reset your password")
            .Say($"Hi {e.Name}, someone asked to reset your password.")
            .Button("Pick a new password", postbox.Link($"/reset-password?email={Uri.EscapeDataString(e.Email)}&token={Uri.EscapeDataString(e.Token)}"))
            .Say("If that wasn't you, you can ignore this email. Your password stays the same."), sensitive: true);
        return Task.CompletedTask;
    }
}

internal sealed class SendTeamInvite(NotificationsDbContext db, Postbox postbox) : InboxHandler<TeamInviteSent, NotificationsDbContext>(db)
{
    protected override Task HandleAsync(TeamInviteSent e, CancellationToken ct)
    {
        var role = e.Role == OrganizerRole.GateStaff ? "gate staff" : e.Role.ToString().ToLowerInvariant();
        postbox.Email(e.Email, new Letter($"Join {e.OrganizerName} on TicketUp")
            .Say($"{e.InvitedBy} invited you to join {e.OrganizerName} as {role}.")
            .Button("See the invite", postbox.Link($"/invite?token={e.Token}"))
            .Say("The invite works for 7 days."), sensitive: true);
        return Task.CompletedTask;
    }
}
