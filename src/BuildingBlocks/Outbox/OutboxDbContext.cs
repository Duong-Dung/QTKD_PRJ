using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;

namespace Qtkd.BuildingBlocks.Outbox;

public sealed class OutboxDbContext : ModuleDbContext
{
    public OutboxDbContext(DbContextOptions<OutboxDbContext> options) : base(options)
    {
    }

    public DbSet<OutboxMessage> Messages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("outbox");

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("outbox_messages", table =>
            {
                table.HasStatusCheck<OutboxMessage, OutboxMessageStatus>("ck_outbox_messages_status");
                table.HasCheckConstraint("ck_outbox_messages_retry_count", "retry_count >= 0 AND max_retries >= 1");
            });

            entity.HasKey(m => m.Id);
            entity.Property(m => m.EventType).HasMaxLength(150).IsRequired();
            entity.Property(m => m.Payload).HasColumnType("jsonb").IsRequired();
            entity.Property(m => m.IdempotencyKey).HasMaxLength(200);
            entity.Property(m => m.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(m => m.LastError).HasMaxLength(2000);

            entity.HasIndex(m => new { m.Status, m.NextRetryAt, m.CreatedAt })
                .HasDatabaseName("ix_outbox_messages_status_next_retry_at");

            entity.HasIndex(m => m.IdempotencyKey)
                .IsUnique()
                .HasFilter("idempotency_key IS NOT NULL")
                .HasDatabaseName("ix_outbox_messages_idempotency_key");

            entity.HasIndex(m => m.AggregateId)
                .HasDatabaseName("ix_outbox_messages_aggregate_id");
        });
    }
}
