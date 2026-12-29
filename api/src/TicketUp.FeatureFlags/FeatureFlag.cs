using System.Security.Cryptography;
using System.Text;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Features;

namespace TicketUp.FeatureFlags;

public enum FlagState { Off, On, Partial }

internal sealed class FeatureFlag : Entity
{
    public required string Name { get; set; }
    public FlagState State { get; set; }

    /// <summary>These people always get the feature while the state is Partial.</summary>
    public List<Guid> UserIds { get; set; } = [];

    /// <summary>The share of signed-in users who get it while the state is Partial.</summary>
    public int Percentage { get; set; }

    public bool IsOnFor(FlagContext context) => State switch
    {
        FlagState.On => true,
        FlagState.Off => false,
        _ => context.UserId is { } user && (UserIds.Contains(user) || BucketOf(Name, user) < Percentage)
    };

    /// <summary>
    /// A number from 0 to 99 that never changes for the same person and flag.
    /// Raising the percentage only adds people, it never drops anyone.
    /// </summary>
    internal static int BucketOf(string name, Guid user)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{name}:{user}"));
        return (int)(BitConverter.ToUInt32(hash) % 100);
    }
}
