using System.Text.Json;
using FraudAlert.Domain.Alerts;
using FraudAlert.Domain.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace FraudAlert.Infrastructure.Persistence;

public sealed class FraudDbContext(DbContextOptions<FraudDbContext> options) : DbContext(options)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public DbSet<ScoredTransaction> Transactions => Set<ScoredTransaction>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<BlocklistEntry> Blocklist => Set<BlocklistEntry>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(20);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ScoredTransaction>(e =>
        {
            e.ToTable("transactions", t =>
            {
                t.HasCheckConstraint("ck_transactions_amount", "amount > 0");
                t.HasCheckConstraint("ck_transactions_score", "score between 0 and 100");
            });
            e.Property(t => t.Id).ValueGeneratedNever();
            e.Property(t => t.ExternalId).HasMaxLength(64);
            e.Property(t => t.RequestHash).HasMaxLength(64);
            e.Property(t => t.CustomerId).HasMaxLength(64);
            e.Property(t => t.Amount).HasPrecision(18, 2);
            e.Property(t => t.DeviceId).HasMaxLength(128);
            e.Property(t => t.BeneficiaryHash).HasMaxLength(64);
            e.Property(t => t.BeneficiaryMasked).HasMaxLength(20);
            e.Property(t => t.MerchantCategoryCode).HasMaxLength(4);
            e.Property(t => t.ModelVersion).HasMaxLength(64);
            e.Property(t => t.Signals)
                .HasColumnType("jsonb")
                .HasConversion(
                    v => JsonSerializer.Serialize(v, Json),
                    v => JsonSerializer.Deserialize<List<Signal>>(v, Json)!,
                    new ValueComparer<IReadOnlyList<Signal>>(
                        (a, b) => a!.SequenceEqual(b!), v => v.Count, v => v.ToList()));

            e.HasIndex(t => t.ExternalId).IsUnique();

            // One index per question the history reader asks; see docs/ARCHITECTURE.md.
            e.HasIndex(t => new { t.CustomerId, t.OccurredAt }).IsDescending(false, true);
            e.HasIndex(t => new { t.CustomerId, t.DeviceId })
                .HasFilter("is_trusted and device_id is not null");
            e.HasIndex(t => new { t.CustomerId, t.BeneficiaryHash })
                .HasFilter("is_trusted and beneficiary_hash is not null");
            e.HasIndex(t => new { t.BeneficiaryHash, t.OccurredAt })
                .HasFilter("beneficiary_hash is not null");
        });

        modelBuilder.Entity<Alert>(e =>
        {
            e.ToTable("alerts");
            e.Property(a => a.Id).ValueGeneratedNever();
            e.Property(a => a.AssignedTo).HasMaxLength(64);
            e.Property(a => a.Version).IsRowVersion();
            e.HasOne<ScoredTransaction>().WithOne().HasForeignKey<Alert>(a => a.TransactionId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(a => a.Events).WithOne().HasForeignKey(v => v.AlertId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(a => a.Events).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasIndex(a => new { a.Status, a.Id }).IsDescending(false, true);
        });

        modelBuilder.Entity<AlertEvent>(e =>
        {
            e.ToTable("alert_events");
            e.Property(v => v.Id).ValueGeneratedNever();
            e.Property(v => v.Actor).HasMaxLength(64);
            e.Property(v => v.Note).HasMaxLength(1100);
        });

        modelBuilder.Entity<BlocklistEntry>(e =>
        {
            e.ToTable("blocklist");
            e.Property(b => b.Id).ValueGeneratedNever();
            e.Property(b => b.Value).HasMaxLength(128);
            e.Property(b => b.DisplayValue).HasMaxLength(128);
            e.Property(b => b.Reason).HasMaxLength(500);
            e.Property(b => b.CreatedBy).HasMaxLength(64);
            e.Property(b => b.RemovedBy).HasMaxLength(64);
            e.HasQueryFilter(b => b.RemovedAt == null);
            e.HasIndex(b => new { b.Kind, b.Value }).IsUnique().HasFilter("removed_at is null");
        });

        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox");
            e.Property(m => m.Id).ValueGeneratedNever();
            e.Property(m => m.Type).HasMaxLength(50);
            e.Property(m => m.Payload).HasColumnType("jsonb");
            e.Property(m => m.LastError).HasMaxLength(500);
            e.HasIndex(m => m.NextAttemptAt).HasFilter("delivered_at is null and abandoned_at is null");
        });
    }
}
