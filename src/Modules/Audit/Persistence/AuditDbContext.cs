using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Audit.Entities;

namespace Qtkd.Modules.Audit.Persistence;

public class AuditDbContext : ModuleDbContext
{
    public AuditDbContext(DbContextOptions<AuditDbContext> options) : base(options)
    {
    }

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("audit");

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasIndex(a => new { a.EntityType, a.EntityId });
            entity.HasIndex(a => a.Timestamp);
            entity.HasIndex(a => new { a.EntityType, a.EntityId, a.Timestamp })
                .HasDatabaseName("ix_audit_logs_entity_type_entity_id_timestamp");

            entity.Property(a => a.EntityType).HasMaxLength(100).IsRequired();
            entity.Property(a => a.EntityId).HasMaxLength(100).IsRequired();
            entity.Property(a => a.Action).HasMaxLength(50).IsRequired();
            entity.Property(a => a.Actor).HasMaxLength(150).IsRequired();
            entity.Property(a => a.BeforeJson).HasColumnType("jsonb");
            entity.Property(a => a.AfterJson).HasColumnType("jsonb");
            entity.Property(a => a.Note).HasMaxLength(1000);
            entity.Property(a => a.CorrelationId).HasMaxLength(100);
        });
    }

    public override int SaveChanges()
    {
        EnforceAppendOnly();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        EnforceAppendOnly();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void EnforceAppendOnly()
    {
        var invalidEntry = ChangeTracker.Entries<AuditLog>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted);

        if (invalidEntry)
        {
            throw new InvalidOperationException(
                "Bảng audit.audit_logs là append-only bất biến; không được phép chỉnh sửa hoặc xóa bản ghi kiểm toán.");
        }
    }
}
