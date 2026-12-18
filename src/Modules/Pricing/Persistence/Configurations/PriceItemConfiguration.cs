using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.Persistence.Configurations;

public class PriceItemConfiguration : IEntityTypeConfiguration<PriceItem>
{
    public void Configure(EntityTypeBuilder<PriceItem> builder)
    {
        builder.ToTable("price_items", table =>
        {
            table.HasCheckConstraint("ck_price_items_unit_price", "unit_price >= 0");
            table.HasCheckConstraint("ck_price_items_vat_rate", "vat_rate >= 0 AND vat_rate <= 1");
            table.HasCheckConstraint("ck_price_items_min_quantity", "min_quantity IS NULL OR min_quantity >= 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.ServiceCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ServiceName).HasMaxLength(256).IsRequired();
        builder.Property(x => x.Unit).HasMaxLength(50).IsRequired();
        builder.Property(x => x.UnitPrice).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.VatRate).HasPrecision(5, 4).IsRequired().HasDefaultValue(0.10m);
        builder.Property(x => x.MinQuantity).HasPrecision(18, 2);
        builder.Property(x => x.Note).HasMaxLength(500);

        builder.HasOne(x => x.ServiceCatalogItem)
            .WithMany(s => s.PriceItems)
            .HasForeignKey(x => x.ServiceCatalogItemId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_price_items_service_catalog_item_id");

        builder.HasOne(x => x.UnitOfMeasure)
            .WithMany(u => u.PriceItems)
            .HasForeignKey(x => x.UnitOfMeasureId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_price_items_unit_of_measure_id");

        builder.HasIndex(x => new { x.PriceListId, x.ServiceCode })
            .IsUnique()
            .HasDatabaseName("uq_price_items_price_list_id_service_code");

        builder.HasIndex(x => x.ServiceCatalogItemId)
            .HasDatabaseName("ix_price_items_service_catalog_item_id");

        builder.HasIndex(x => x.UnitOfMeasureId)
            .HasDatabaseName("ix_price_items_unit_of_measure_id");
    }
}
