using Microsoft.EntityFrameworkCore;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Audit;
using TicketUp.SharedKernel.Data;

namespace TicketUp.Payments;

/// <summary>
/// Abandoned means the buyer picked another way to pay. We keep checking it for a day in case the money still comes.
/// NeedsReview means money came but the amount or currency was wrong.
/// </summary>
public enum PaymentStatus { Pending, Succeeded, Failed, Abandoned, NeedsReview }

internal sealed class Payment : Entity
{
    public Guid OrderId { get; set; }
    public Guid EventId { get; set; }
    public Guid BuyerId { get; set; }
    public required string Provider { get; set; }
    public required string Method { get; set; }
    public PaymentStatus Status { get; set; }
    public long Amount { get; set; }
    public required string Currency { get; set; }

    [AuditMask]
    public string? Phone { get; set; }

    /// <summary>The provider's own ID for this payment.</summary>
    public string? ProviderReference { get; set; }

    /// <summary>The provider's number for the money itself. Some need it to pay back.</summary>
    public string? Receipt { get; set; }

    [AuditIgnore]
    public string? RedirectUrl { get; set; }
    public string? Problem { get; set; }
    public DateTime? SucceededAtUtc { get; set; }

    [AuditIgnore]
    public DateTime NextCheckAtUtc { get; set; }
}

public enum RefundStatus { Pending, Sent, Done, NeedsAttention }

internal sealed class Refund : Entity
{
    public Guid PaymentId { get; set; }
    public Guid OrderId { get; set; }
    public long Amount { get; set; }
    public required string Currency { get; set; }
    public List<Guid> TicketIds { get; set; } = [];
    public required string Reason { get; set; }
    public RefundStatus Status { get; set; }
    public int Attempts { get; set; }

    [AuditIgnore]
    public DateTime NextAttemptAtUtc { get; set; }

    /// <summary>When the provider took it. We wait for its answer from here.</summary>
    public DateTime? SentAtUtc { get; set; }
    public string? ProviderReference { get; set; }
    public string? Problem { get; set; }

    /// <summary>Set when an admin sent the money outside the app.</summary>
    public string? PaidByHandReference { get; set; }
    public DateTime? DoneAtUtc { get; set; }
}

public enum LedgerKind { Sale, Fee, Refund, FeeReturned, Payout }

/// <summary>
/// One line in what we owe an organizer. Rows are only ever added. The balance is their sum.
/// Plus means we owe them more, minus means less.
/// </summary>
internal sealed class LedgerEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OrganizerId { get; set; }

    /// <summary>Empty for payouts, which cover many events.</summary>
    public Guid? EventId { get; set; }
    public Guid? OrderId { get; set; }
    public required string Currency { get; set; }
    public LedgerKind Kind { get; set; }
    public long Amount { get; set; }

    /// <summary>Unique, such as "sale:order-id", so nothing is ever counted twice.</summary>
    public required string Reference { get; set; }
    public DateTime AtUtc { get; set; }
}

internal sealed class Payout : Entity
{
    public Guid OrganizerId { get; set; }
    public required string Currency { get; set; }
    public long Amount { get; set; }
    public required string Reference { get; set; }
    public string? Note { get; set; }
}

public enum PayoutMethod { MobileMoney, Bank }

internal sealed class PayoutDetails : Entity
{
    public Guid OrganizerId { get; set; }
    public PayoutMethod Method { get; set; }

    /// <summary>The bank or mobile network.</summary>
    public required string Institution { get; set; }
    public required string AccountName { get; set; }

    [AuditMask]
    public required string AccountNumber { get; set; }
}

/// <summary>Our own copy of when each event ends, because money can only be paid out after that.</summary>
internal sealed class EventEnd
{
    public Guid EventId { get; set; }
    public Guid OrganizerId { get; set; }
    public DateTime EndsAtUtc { get; set; }
}

/// <summary>What the pretend provider remembers. Real providers keep this on their side.</summary>
internal sealed class MockCharge
{
    public required string Reference { get; set; }
    public long Amount { get; set; }
    public required string Currency { get; set; }
    public MockOutcome? Outcome { get; set; }

    /// <summary>When the outcome starts to show. Used for payments that come late.</summary>
    public DateTime ShowsAtUtc { get; set; }
    public DateTime OrderExpiresAtUtc { get; set; }
}

public enum MockOutcome { Approve, Decline, NeverAnswer, ApproveLate, ApproveButRefundFails }

internal sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : ModuleDbContext(options, "payments")
{
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<LedgerEntry> Ledger => Set<LedgerEntry>();
    public DbSet<Payout> Payouts => Set<Payout>();
    public DbSet<PayoutDetails> PayoutDetails => Set<PayoutDetails>();
    public DbSet<EventEnd> EventEnds => Set<EventEnd>();
    public DbSet<MockCharge> MockCharges => Set<MockCharge>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<Payment>(b =>
        {
            b.ToTable("payments");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Provider).HasMaxLength(30);
            b.Property(x => x.Method).HasMaxLength(30);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Phone).HasMaxLength(20);
            b.Property(x => x.ProviderReference).HasMaxLength(200);
            b.Property(x => x.Receipt).HasMaxLength(100);
            b.Property(x => x.RedirectUrl).HasMaxLength(2000);
            b.Property(x => x.Problem).HasMaxLength(500);
            b.HasIndex(x => new { x.Provider, x.ProviderReference }).IsUnique();
            // One payment at a time per order.
            b.HasIndex(x => x.OrderId).IsUnique().HasFilter("status = 'Pending'").HasDatabaseName("ix_payments_one_pending");
            b.HasIndex(x => new { x.OrderId, x.Status });
            b.HasIndex(x => x.NextCheckAtUtc).HasFilter("status in ('Pending', 'Abandoned')");
        });
        model.Entity<Refund>(b =>
        {
            b.ToTable("refunds");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Reason).HasMaxLength(300);
            b.Property(x => x.ProviderReference).HasMaxLength(200);
            b.Property(x => x.Problem).HasMaxLength(500);
            b.Property(x => x.PaidByHandReference).HasMaxLength(100);
            b.HasIndex(x => x.OrderId);
            b.HasIndex(x => x.NextAttemptAtUtc).HasFilter("status in ('Pending', 'Sent')");
            b.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId);
        });
        model.Entity<LedgerEntry>(b =>
        {
            b.ToTable("ledger_entries");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Reference).HasMaxLength(100);
            b.HasIndex(x => x.Reference).IsUnique();
            b.HasIndex(x => new { x.OrganizerId, x.Currency });
            b.HasIndex(x => x.OrderId);
        });
        model.Entity<Payout>(b =>
        {
            b.ToTable("payouts");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Reference).HasMaxLength(100);
            b.Property(x => x.Note).HasMaxLength(500);
            b.HasIndex(x => x.OrganizerId);
        });
        model.Entity<PayoutDetails>(b =>
        {
            b.ToTable("payout_details");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Institution).HasMaxLength(100);
            b.Property(x => x.AccountName).HasMaxLength(100);
            b.Property(x => x.AccountNumber).HasMaxLength(50);
            b.HasIndex(x => x.OrganizerId).IsUnique();
        });
        model.Entity<EventEnd>(b =>
        {
            b.ToTable("event_ends");
            b.HasKey(x => x.EventId);
            b.Property(x => x.EventId).ValueGeneratedNever();
        });
        model.Entity<MockCharge>(b =>
        {
            b.ToTable("mock_charges");
            b.HasKey(x => x.Reference);
            b.Property(x => x.Reference).HasMaxLength(60);
            b.Property(x => x.Currency).HasMaxLength(3);
        });
    }

    /// <summary>Lets one thing at a time touch this order or organizer. The lock ends with the transaction.</summary>
    public Task LockAsync(Guid id, CancellationToken ct) => Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({id.ToString()}, 0))", ct);
}
