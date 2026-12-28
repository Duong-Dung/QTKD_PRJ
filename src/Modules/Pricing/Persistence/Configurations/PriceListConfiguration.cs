using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.Persistence.Configurations;

public class PriceListConfiguration : IEntityTypeConfiguration<PriceList>
{
    public void Configure(EntityTypeBuilder<PriceList> builder)
    {
        builder.ToTable("price_lists", table =>
        {
            table.HasCheckConstraint(
                "ck_price_lists_scope",
                RelationalCheck.InEnum<PriceListScope>("scope"));
            table.HasStatusCheck<PriceList, PriceListStatus>("ck_price_lists_status");
            table.HasCheckConstraint("ck_price_lists_valid_dates", "valid_from <= valid_to");
            table.HasCheckConstraint("ck_price_lists_version", "version >= 1");
            table.HasCheckConstraint(
                "ck_price_lists_scope_target",
                "contract_id IS NOT NULL AND ((scope = 'Customer' AND customer_id IS NOT NULL) " +
                "OR (scope = 'Contract') " +
                "OR (scope = 'ServiceCategory' AND (service_category_id IS NOT NULL OR length(btrim(service_category)) > 0)))");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(256).IsRequired();
        builder.Property(x => x.Scope).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.ContractId).IsRequired();
        builder.Property(x => x.ServiceCategory).HasMaxLength(100).IsRequired();
        builder.Property(x => x.ValidFrom).IsRequired();
        builder.Property(x => x.ValidTo).IsRequired();
        builder.Property(x => x.Currency).HasColumnType("char(3)").IsRequired().HasDefaultValue("VND");
        builder.Property(x => x.Version).IsRequired().HasDefaultValue(1);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.IsUsed).IsRequired().HasDefaultValue(false);
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.Property(x => x.RejectionReason).HasMaxLength(500);

        builder.HasOne(x => x.Category)
            .WithMany(c => c.PriceLists)
            .HasForeignKey(x => x.ServiceCategoryId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_price_lists_service_category_id");

        builder.HasOne(x => x.PreviousVersion)
            .WithMany(x => x.NextVersions)
            .HasForeignKey(x => x.PreviousVersionId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_price_lists_previous_version_id");

        builder.HasMany(x => x.Items)
            .WithOne(i => i.PriceList)
            .HasForeignKey(i => i.PriceListId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_price_items_price_lists_price_list_id");

        builder.HasIndex(x => new { x.Code, x.Version })
            .IsUnique()
            .HasDatabaseName("uq_price_lists_code_version");

        builder.HasIndex(x => x.CustomerId)
            .HasDatabaseName("ix_price_lists_customer_id");

        builder.HasIndex(x => x.ContractId)
            .HasDatabaseName("ix_price_lists_contract_id");

        builder.HasIndex(x => x.ServiceCategoryId)
            .HasDatabaseName("ix_price_lists_service_category_id");

        builder.HasIndex(x => x.PreviousVersionId)
            .HasDatabaseName("ix_price_lists_previous_version_id");

        builder.HasIndex(x => new { x.Scope, x.Status, x.ValidFrom, x.ValidTo })
            .HasDatabaseName("ix_price_lists_scope_status_dates");

        builder.HasIndex(x => new { x.ContractId, x.ServiceCategory, x.Status, x.ValidFrom, x.ValidTo })
            .HasDatabaseName("ix_price_lists_contract_service_status_dates");
    }
}
