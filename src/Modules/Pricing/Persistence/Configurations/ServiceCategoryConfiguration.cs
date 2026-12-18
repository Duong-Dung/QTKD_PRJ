using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.Persistence.Configurations;

public class ServiceCategoryConfiguration : IEntityTypeConfiguration<ServiceCategory>
{
    public void Configure(EntityTypeBuilder<ServiceCategory> builder)
    {
        builder.ToTable("service_categories", table =>
        {
            table.HasCheckConstraint("ck_service_categories_display_order", "display_order >= 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(150).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.DisplayOrder).IsRequired().HasDefaultValue(0);
        builder.Property(x => x.IsActive).IsRequired().HasDefaultValue(true);

        builder.HasIndex(x => x.Code)
            .IsUnique()
            .HasDatabaseName("uq_service_categories_code");

        builder.HasIndex(x => x.IsActive)
            .HasDatabaseName("ix_service_categories_is_active");
    }
}
