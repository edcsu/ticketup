using MediatR;
using TicketUp.SharedKernel;

namespace TicketUp.Users.Contracts;

/// <param name="WantsSms">True if they asked for text messages and gave a number.</param>
public sealed record UserInfo(Guid Id, string Name, string Email, bool EmailConfirmed, string? Phone, bool WantsSms);

/// <summary>Looks up many people at once. Unknown IDs are simply left out.</summary>
public sealed record GetUsersQuery(IReadOnlyCollection<Guid> Ids) : IRequest<IReadOnlyDictionary<Guid, UserInfo>>;

/// <summary>Finds an account by email, or null if there is none.</summary>
public sealed record FindUserByEmailQuery(string Email) : IRequest<UserInfo?>;

public sealed record EmailConfirmationRequested(Guid UserId, string Email, string Name, string Token) : IntegrationEvent, ISensitiveEvent;

public sealed record PasswordResetRequested(Guid UserId, string Email, string Name, string Token) : IntegrationEvent, ISensitiveEvent;

/// <summary>The person proved the address is theirs. Anything waiting for that address can be handed over.</summary>
public sealed record EmailConfirmed(Guid UserId, string Email) : IntegrationEvent;
