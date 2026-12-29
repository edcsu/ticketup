using MediatR;
using Microsoft.Extensions.Configuration;
using TicketUp.SharedKernel.Features;
using TicketUp.Users.Contracts;

namespace TicketUp.Notifications;

/// <summary>
/// Adds messages to the queue. They are saved together with the "event handled" note,
/// so nobody gets the same message twice.
/// </summary>
internal sealed class Postbox(NotificationsDbContext db, ISender sender, FeatureChecker features, IConfiguration config, TimeProvider clock)
{
    private const int MaxSmsLength = 300;

    /// <summary>A full link into the web app.</summary>
    public string Link(string path) => (config["Web:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/') + path;

    public void Email(string to, Letter letter, bool sensitive = false) => Add(Channel.Email, to, letter.Subject, letter.ToHtml(), sensitive);

    /// <summary>Emails these people. If there's a short text too, it goes to those who asked for texts.</summary>
    public async Task TellAsync(IReadOnlyCollection<Guid> userIds, Func<UserInfo, Letter> letter, string? sms, CancellationToken ct)
    {
        var users = await sender.Send(new GetUsersQuery(userIds), ct);
        var smsOn = sms is not null && await features.IsOnAsync(Features.Sms, ct);
        foreach (var user in users.Values)
        {
            Email(user.Email, letter(user));
            if (smsOn && user is { WantsSms: true, Phone: { } phone })
                Add(Channel.Sms, phone, "", sms!.Length <= MaxSmsLength ? sms : sms[..MaxSmsLength], sensitive: false);
        }
    }

    private void Add(Channel channel, string to, string subject, string body, bool sensitive)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        db.Messages.Add(new Message
        {
            Channel = channel,
            To = to,
            Subject = subject.Length <= 200 ? subject : subject[..200],
            Body = body,
            Sensitive = sensitive,
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        });
    }
}
