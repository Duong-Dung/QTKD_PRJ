using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qtkd.Modules.Production.Entities;

namespace Qtkd.Modules.Production.Persistence.Configurations;

public class ProductionRecordConfiguration : IEntityTypeConfiguration<ProductionRecord>
{
    public void Configure(EntityTypeBuilder<ProductionRecord> builder)
    {
        builder.ToTable("production_records", "public", table =>
            table.HasCheckConstraint("ck_production_records_quantity", "quantity >= 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ServiceCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Unit).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Quantity).HasPrecision(18, 4);
        builder.Property(x => x.Source).HasMaxLength(100);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.HasIndex(x => new { x.ContractId, x.OccurredOn });
    }
}
