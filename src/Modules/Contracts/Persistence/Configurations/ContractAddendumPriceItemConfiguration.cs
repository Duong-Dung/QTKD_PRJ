using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qtkd.Modules.Contracts.Entities;

namespace Qtkd.Modules.Contracts.Persistence.Configurations;

public class ContractAddendumPriceItemConfiguration : IEntityTypeConfiguration<ContractAddendumPriceItem>
{
    public void Configure(EntityTypeBuilder<ContractAddendumPriceItem> builder)
    {
        builder.ToTable("contract_addendum_price_items", table =>
        {
            table.HasCheckConstraint("ck_contract_addendum_price_items_unit_price", "new_unit_price >= 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.ServiceCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ServiceName).HasMaxLength(256).IsRequired();
        builder.Property(x => x.Unit).HasMaxLength(50).IsRequired();
        builder.Property(x => x.NewUnitPrice).HasPrecision(18, 2).IsRequired();

        builder.HasIndex(x => new { x.AddendumId, x.ServiceCode })
            .IsUnique()
            .HasDatabaseName("uq_contract_addendum_price_items_addendum_service");
    }
}
