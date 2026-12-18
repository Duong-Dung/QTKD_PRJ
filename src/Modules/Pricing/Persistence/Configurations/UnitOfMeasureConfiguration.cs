using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.Persistence.Configurations;

public class UnitOfMeasureConfiguration : IEntityTypeConfiguration<UnitOfMeasure>
{
    public void Configure(EntityTypeBuilder<UnitOfMeasure> builder)
    {
        builder.ToTable("units_of_measure");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Symbol).HasMaxLength(20);
        builder.Property(x => x.Description).HasMaxLength(300);
        builder.Property(x => x.IsActive).IsRequired().HasDefaultValue(true);

        builder.HasIndex(x => x.Code)
            .IsUnique()
            .HasDatabaseName("uq_units_of_measure_code");

        builder.HasIndex(x => x.IsActive)
            .HasDatabaseName("ix_units_of_measure_is_active");
    }
}
