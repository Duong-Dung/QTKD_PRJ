using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Production.Entities;

namespace Qtkd.Modules.Production.Persistence;

public class ProductionDbContext : ModuleDbContext
{
    public ProductionDbContext(DbContextOptions<ProductionDbContext> options) : base(options)
    {
    }

    public DbSet<ProductionPeriod> Periods => Set<ProductionPeriod>();
    public DbSet<BillingPeriodUnlockLog> UnlockLogs => Set<BillingPeriodUnlockLog>();
    public DbSet<ProductionRecord> Records => Set<ProductionRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("production");

        modelBuilder.Entity<ProductionPeriod>(entity =>
        {
            entity.ToTable("billing_periods", table =>
            {
                table.HasCheckConstraint("ck_billing_periods_valid_dates", "from_date <= to_date");
                table.HasStatusCheck<ProductionPeriod, BillingPeriodStatus>("ck_billing_periods_status");
            });

            entity.HasIndex(p => new { p.ContractId, p.PeriodCode }).IsUnique();
            entity.HasIndex(p => new { p.ContractId, p.FromDate, p.ToDate });
            entity.Property(p => p.PeriodCode).HasMaxLength(50).IsRequired();
            entity.Property(p => p.Name).HasMaxLength(150).IsRequired();
            entity.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(p => p.LockedBy).HasMaxLength(150);

            entity.HasMany(p => p.Records)
                .WithOne(r => r.Period)
                .HasForeignKey(r => r.PeriodId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(p => p.UnlockLogs)
                .WithOne(l => l.Period)
                .HasForeignKey(l => l.PeriodId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BillingPeriodUnlockLog>(entity =>
        {
            entity.ToTable("billing_period_unlock_logs");
            entity.HasIndex(l => new { l.PeriodId, l.UnlockedAt });
            entity.Property(l => l.UnlockedByName).HasMaxLength(150).IsRequired();
            entity.Property(l => l.Reason).HasMaxLength(1000).IsRequired();
        });

        modelBuilder.Entity<ProductionRecord>(entity =>
        {
            entity.ToTable("production_records", table =>
            {
                table.HasCheckConstraint("ck_production_records_quantity_non_negative", "quantity >= 0");
            });
            entity.Property(r => r.ServiceCode).HasMaxLength(50).IsRequired();
            entity.Property(r => r.Quantity).HasPrecision(18, 4);
            entity.Property(r => r.Unit).HasMaxLength(50).IsRequired();
            entity.Property(r => r.Source).HasMaxLength(100);
            entity.Property(r => r.Note).HasMaxLength(500);
        });
    }
}
