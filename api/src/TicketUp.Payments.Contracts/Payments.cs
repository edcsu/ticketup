using TicketUp.SharedKernel;

namespace TicketUp.Payments.Contracts;

/// <summary>The provider confirmed this money arrived. Amount and currency were already checked.</summary>
public sealed record PaymentSucceeded(Guid PaymentId, Guid OrderId, long Amount, string Currency) : IntegrationEvent;

/// <summary>The buyer has their money back, through the provider or paid by hand.</summary>
/// <param name="TicketIds">Empty when a whole payment went back and no tickets were ever made.</param>
public sealed record RefundFinished(Guid RefundId, Guid OrderId, IReadOnlyList<Guid> TicketIds, long Amount, string Currency) : IntegrationEvent;

/// <summary>Our fee on a sale, or a negative amount when it goes back with a refund.</summary>
public sealed record FeeRecorded(Guid EventId, string Currency, long Amount, DateTime AtUtc) : IntegrationEvent;

public sealed record PayoutRecorded(Guid OrganizerId, string Currency, long Amount, string Reference) : IntegrationEvent;

public sealed record PayoutDetailsChanged(Guid OrganizerId, Guid ChangedById) : IntegrationEvent;
