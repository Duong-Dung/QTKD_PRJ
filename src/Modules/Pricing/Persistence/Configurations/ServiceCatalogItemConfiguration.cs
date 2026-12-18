using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.Persistence.Configurations;

public class ServiceCatalogItemConfiguration : IEntityTypeConfiguration<ServiceCatalogItem>
{
    public void Configure(EntityTypeBuilder<ServiceCatalogItem> builder)
    {
        builder.ToTable("service_catalog_items", table =>
        {
            table.HasCheckConstraint("ck_service_catalog_items_default_unit_price", "default_unit_price >= 0");
            table.HasCheckConstraint("ck_service_catalog_items_vat_rate", "vat_rate >= 0 AND vat_rate <= 1");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(256).IsRequired();
        builder.Property(x => x.DefaultUnit).HasMaxLength(50).IsRequired();
        builder.Property(x => x.DefaultUnitPrice).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.VatRate).HasPrecision(5, 4).IsRequired().HasDefaultValue(0.10m);
        builder.Property(x => x.IsRequiredForBilling).IsRequired().HasDefaultValue(false);
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.IsActive).IsRequired().HasDefaultValue(true);

        builder.HasOne(x => x.ServiceCategory)
            .WithMany(c => c.Services)
            .HasForeignKey(x => x.ServiceCategoryId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_service_catalog_items_service_category_id");

        builder.HasOne(x => x.UnitOfMeasure)
            .WithMany(u => u.Services)
            .HasForeignKey(x => x.UnitOfMeasureId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_service_catalog_items_unit_of_measure_id");

        builder.HasIndex(x => x.Code)
            .IsUnique()
            .HasDatabaseName("uq_service_catalog_items_code");

        builder.HasIndex(x => x.ServiceCategoryId)
            .HasDatabaseName("ix_service_catalog_items_service_category_id");

        builder.HasIndex(x => x.UnitOfMeasureId)
            .HasDatabaseName("ix_service_catalog_items_unit_of_measure_id");
    }
}
