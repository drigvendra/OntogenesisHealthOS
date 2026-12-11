using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Core.Subscriptions;

/// <summary>An organization's subscription (one per tenant): the plan, billing period and current paid-for period.</summary>
public sealed class Subscription
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string PlanCode { get; set; }
    public required string Period { get; set; }
    public string Status { get; set; } = "active";
    public DateTimeOffset CurrentPeriodStart { get; set; }
    public DateTimeOffset CurrentPeriodEnd { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public string? NextPlanCode { get; set; }
    public string? NextPeriod { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

/// <summary>An add-on module on a subscription. Never deleted: a removal is scheduled for the renewal, then the item ends.</summary>
public sealed class SubscriptionItem
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid SubscriptionId { get; set; }
    public required string Feature { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public Guid? AddedBy { get; set; }
    public bool RemoveAtRenewal { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

/// <summary>
/// An invoice from HealthOS to the organization. Lines are a snapshot of the quote (jsonb). Paying it extends the licences of
/// <see cref="Features"/> to <see cref="PeriodEnd"/> plus the grace days. A paid invoice never changes.
/// </summary>
public sealed class SubscriptionInvoice
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid SubscriptionId { get; set; }
    public required string Number { get; set; }
    public required string Kind { get; set; }
    public DateTimeOffset PeriodStart { get; set; }
    public DateTimeOffset PeriodEnd { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public required string Currency { get; set; }
    public required string Quote { get; set; }
    public long SubtotalMinor { get; set; }
    public long TaxMinor { get; set; }
    public long TotalMinor { get; set; }
    public required string[] Features { get; set; }
    public string Status { get; set; } = "open";
    public DateTimeOffset? PaidAt { get; set; }
    public Guid? PaidBy { get; set; }
    public string? PaymentMethod { get; set; }
    public string? PaymentReference { get; set; }
}

public sealed class SubscriptionsDbContext(DbContextOptions<SubscriptionsDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "core_subscriptions";

    protected override string Schema => SchemaName;

    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SubscriptionItem> Items => Set<SubscriptionItem>();
    public DbSet<SubscriptionInvoice> Invoices => Set<SubscriptionInvoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Subscription>(e =>
        {
            e.ToTable("subscription");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PlanCode).HasColumnName("plan_code").HasMaxLength(64);
            e.Property(x => x.Period).HasColumnName("period").HasMaxLength(10);
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(10);
            e.Property(x => x.CurrentPeriodStart).HasColumnName("current_period_start");
            e.Property(x => x.CurrentPeriodEnd).HasColumnName("current_period_end");
            e.Property(x => x.CancelAtPeriodEnd).HasColumnName("cancel_at_period_end");
            e.Property(x => x.NextPlanCode).HasColumnName("next_plan_code").HasMaxLength(64);
            e.Property(x => x.NextPeriod).HasColumnName("next_period").HasMaxLength(10);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        });
        modelBuilder.Entity<SubscriptionItem>(e =>
        {
            e.ToTable("subscription_item");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.SubscriptionId).HasColumnName("subscription_id");
            e.Property(x => x.Feature).HasColumnName("feature").HasMaxLength(128);
            e.Property(x => x.AddedAt).HasColumnName("added_at");
            e.Property(x => x.AddedBy).HasColumnName("added_by");
            e.Property(x => x.RemoveAtRenewal).HasColumnName("remove_at_renewal");
            e.Property(x => x.EndedAt).HasColumnName("ended_at");
        });
        modelBuilder.Entity<SubscriptionInvoice>(e =>
        {
            e.ToTable("subscription_invoice");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.SubscriptionId).HasColumnName("subscription_id");
            e.Property(x => x.Number).HasColumnName("number").HasMaxLength(32);
            e.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(10);
            e.Property(x => x.PeriodStart).HasColumnName("period_start");
            e.Property(x => x.PeriodEnd).HasColumnName("period_end");
            e.Property(x => x.IssuedAt).HasColumnName("issued_at");
            e.Property(x => x.DueAt).HasColumnName("due_at");
            e.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3).IsFixedLength();
            e.Property(x => x.Quote).HasColumnName("quote").HasColumnType("jsonb");
            e.Property(x => x.SubtotalMinor).HasColumnName("subtotal_minor");
            e.Property(x => x.TaxMinor).HasColumnName("tax_minor");
            e.Property(x => x.TotalMinor).HasColumnName("total_minor");
            e.Property(x => x.Features).HasColumnName("features");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(8);
            e.Property(x => x.PaidAt).HasColumnName("paid_at");
            e.Property(x => x.PaidBy).HasColumnName("paid_by");
            e.Property(x => x.PaymentMethod).HasColumnName("payment_method").HasMaxLength(32);
            e.Property(x => x.PaymentReference).HasColumnName("payment_reference").HasMaxLength(64);
        });
    }
}
