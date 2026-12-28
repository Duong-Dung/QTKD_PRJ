using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Payments.Entities;

namespace Qtkd.Modules.Payments.Persistence;

public class PaymentsDbContext : ModuleDbContext
{
    public PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : base(options)
    {
    }

    public DbSet<PaymentStatement> Statements => Set<PaymentStatement>();
    public DbSet<PaymentLine> Lines => Set<PaymentLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("payments");

        modelBuilder.Entity<PaymentStatement>(entity =>
        {
            entity.ToTable("payment_statements", table =>
            {
                table.HasStatusCheck<PaymentStatement, PaymentStatementStatus>("ck_payment_statements_status");
                table.HasCheckConstraint(
                    "ck_payment_statements_amounts",
                    "total_amount >= 0 AND vat_amount >= 0 AND grand_total >= 0");
            });
            entity.HasIndex(s => s.StatementNumber).IsUnique();
            entity.HasIndex(s => new { s.ContractId, s.PeriodId })
                .IsUnique()
                .HasFilter("status <> 'Cancelled' AND is_adjustment = false")
                .HasDatabaseName("ix_payment_statements_active_contract_period");
            entity.HasIndex(s => s.OriginalStatementId)
                .HasDatabaseName("ix_payment_statements_original_statement_id");
            entity.HasIndex(s => new { s.Status, s.CreatedAt })
                .HasDatabaseName("ix_payment_statements_status_created_at");
            entity.HasIndex(s => new { s.ContractId, s.CreatedAt })
                .HasDatabaseName("ix_payment_statements_contract_id_created_at");

            entity.Property(s => s.StatementNumber).HasMaxLength(100).IsRequired();
            entity.Property(s => s.PeriodCode).HasMaxLength(50);
            entity.Property(s => s.PeriodName).HasMaxLength(150);
            entity.Property(s => s.TotalAmount).HasPrecision(18, 2);
            entity.Property(s => s.VatAmount).HasPrecision(18, 2);
            entity.Property(s => s.GrandTotal).HasPrecision(18, 2);
            entity.Property(s => s.Status).HasConversion<string>().HasMaxLength(30);
            entity.Property(s => s.ReconciledByName).HasMaxLength(150);
            entity.Property(s => s.CustomerConfirmationNote).HasMaxLength(1000);
            entity.Property(s => s.CancelReason).HasMaxLength(1000);
            entity.Property(s => s.CancelledByName).HasMaxLength(150);
            entity.Property(s => s.AdjustmentReason).HasMaxLength(1000);

            entity.HasMany(s => s.Lines)
                .WithOne(l => l.Statement)
                .HasForeignKey(l => l.StatementId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PaymentLine>(entity =>
        {
            entity.ToTable("payment_lines", table =>
            {
                table.HasCheckConstraint(
                    "ck_payment_lines_values",
                    "unit_price >= 0 AND quantity >= 0 AND amount >= 0 AND vat_rate >= 0 AND vat_rate <= 1 AND vat_amount >= 0 AND line_total >= 0");
            });
            entity.Property(l => l.ServiceCode).HasMaxLength(50).IsRequired();
            entity.Property(l => l.ServiceName).HasMaxLength(256).IsRequired();
            entity.Property(l => l.Unit).HasMaxLength(50).IsRequired();
            entity.Property(l => l.UnitPrice).HasPrecision(18, 2);
            entity.Property(l => l.Quantity).HasPrecision(18, 4);
            entity.Property(l => l.Amount).HasPrecision(18, 2);
            entity.Property(l => l.VatRate).HasPrecision(5, 4);
            entity.Property(l => l.VatAmount).HasPrecision(18, 2);
            entity.Property(l => l.LineTotal).HasPrecision(18, 2);
        });
    }
}
