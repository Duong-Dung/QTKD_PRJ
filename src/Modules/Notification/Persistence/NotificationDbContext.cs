using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Notification.Entities;

namespace Qtkd.Modules.Notification.Persistence;

public class NotificationDbContext : ModuleDbContext
{
    public NotificationDbContext(DbContextOptions<NotificationDbContext> options) : base(options)
    {
    }

    public DbSet<NotificationMessage> Notifications => Set<NotificationMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("notifications");

        modelBuilder.Entity<NotificationMessage>(entity =>
        {
            entity.ToTable("notifications", table =>
            {
                table.HasCheckConstraint(
                    "ck_notifications_type_not_empty",
                    "length(trim(type)) > 0");
            });

            entity.HasKey(n => n.Id);
            entity.Property(n => n.UserId).IsRequired();
            entity.Property(n => n.Title).HasMaxLength(256).IsRequired();
            entity.Property(n => n.Content).HasMaxLength(1000).IsRequired();
            entity.Property(n => n.Type).HasMaxLength(50).IsRequired();
            entity.Property(n => n.EntityType).HasMaxLength(50);
            entity.Property(n => n.EntityId);
            entity.Property(n => n.IsRead).HasDefaultValue(false).IsRequired();
            entity.Property(n => n.ReadAt);
            entity.Property(n => n.ActionUrl).HasMaxLength(500);
            entity.Property(n => n.DeduplicationKey).HasMaxLength(200);

            entity.HasIndex(n => new { n.UserId, n.IsRead, n.CreatedAt })
                .HasDatabaseName("ix_notifications_user_read_created");

            entity.HasIndex(n => new { n.UserId, n.CreatedAt })
                .HasDatabaseName("ix_notifications_user_created");

            entity.HasIndex(n => new { n.EntityType, n.EntityId })
                .HasDatabaseName("ix_notifications_entity");

            entity.HasIndex(n => n.DeduplicationKey)
                .IsUnique()
                .HasFilter("deduplication_key IS NOT NULL")
                .HasDatabaseName("uq_notifications_deduplication_key");
        });
    }
}
