using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.ESign.Entities;

namespace Qtkd.Modules.ESign.Persistence;

public class ESignDbContext : ModuleDbContext
{
    public ESignDbContext(DbContextOptions<ESignDbContext> options) : base(options)
    {
    }

    public DbSet<EsignSession> Sessions => Set<EsignSession>();
    public DbSet<EsignWebhookLog> WebhookLogs => Set<EsignWebhookLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("esign");

        modelBuilder.Entity<EsignSession>(entity =>
        {
            entity.ToTable("signing_sessions", table =>
            {
                table.HasStatusCheck<EsignSession, EsignSessionStatus>("ck_signing_sessions_status");
                table.HasCheckConstraint("ck_signing_sessions_attempt_number", "attempt_number >= 1");
            });

            entity.HasKey(s => s.Id);
            entity.Property(s => s.DocumentType).HasMaxLength(50).IsRequired();
            entity.Property(s => s.DocumentCode).HasMaxLength(100).IsRequired();
            entity.Property(s => s.DocumentHash).HasMaxLength(256).IsRequired();
            entity.Property(s => s.ProviderSessionId).HasMaxLength(120);
            entity.Property(s => s.ProviderName).HasMaxLength(100).IsRequired();
            entity.Property(s => s.SignerName).HasMaxLength(150).IsRequired();
            entity.Property(s => s.SignerEmail).HasMaxLength(256).IsRequired();
            entity.Property(s => s.CallbackUrl).HasMaxLength(500).IsRequired();
            entity.Property(s => s.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(s => s.FailureReason).HasMaxLength(1000);
            entity.Property(s => s.LastWebhookEventId).HasMaxLength(150);

            entity.HasIndex(s => new { s.DocumentType, s.DocumentId, s.AttemptNumber })
                .IsUnique()
                .HasDatabaseName("ix_signing_sessions_document_attempt");

            entity.HasIndex(s => s.ProviderSessionId)
                .IsUnique()
                .HasFilter("provider_session_id IS NOT NULL")
                .HasDatabaseName("ix_signing_sessions_provider_session_id");

            entity.HasIndex(s => new { s.DocumentId, s.Status })
                .HasDatabaseName("ix_signing_sessions_document_status");

            entity.HasMany(s => s.WebhookLogs)
                .WithOne(l => l.Session)
                .HasForeignKey(l => l.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EsignWebhookLog>(entity =>
        {
            entity.ToTable("esign_webhook_logs");
            entity.HasKey(l => l.Id);
            entity.Property(l => l.EventId).HasMaxLength(150).IsRequired();
            entity.Property(l => l.ReportedStatus).HasMaxLength(30).IsRequired();
            entity.Property(l => l.Reason).HasMaxLength(1000);
            entity.Property(l => l.PayloadJson).HasColumnType("jsonb").IsRequired();

            entity.HasIndex(l => l.EventId)
                .IsUnique()
                .HasDatabaseName("ix_esign_webhook_logs_event_id");

            entity.HasIndex(l => new { l.SessionId, l.ReceivedAt })
                .HasDatabaseName("ix_esign_webhook_logs_session_received");
        });
    }
}
