using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.Persistence;

public class PricingDbContext : ModuleDbContext
{
    public PricingDbContext(DbContextOptions<PricingDbContext> options) : base(options)
    {
    }

    public DbSet<ServiceCatalogItem> ServiceCatalog => Set<ServiceCatalogItem>();
    public DbSet<UnitOfMeasure> Units => Set<UnitOfMeasure>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<PriceItem> PriceItems => Set<PriceItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("pricing");

        modelBuilder.Entity<ServiceCatalogItem>(entity =>
        {
            entity.ToTable("service_catalog_items");
            entity.HasIndex(s => s.Code).IsUnique();
            entity.Property(s => s.Code).HasMaxLength(50).IsRequired();
            entity.Property(s => s.Name).HasMaxLength(256).IsRequired();
            entity.Property(s => s.ServiceCategory).HasMaxLength(100).IsRequired();
            entity.Property(s => s.DefaultUnit).HasMaxLength(50).IsRequired();
        });

        modelBuilder.Entity<UnitOfMeasure>(entity =>
        {
            entity.ToTable("unit_of_measures");
            entity.HasIndex(u => u.Code).IsUnique();
            entity.Property(u => u.Code).HasMaxLength(50).IsRequired();
            entity.Property(u => u.Name).HasMaxLength(100).IsRequired();
        });

        modelBuilder.Entity<PriceList>(entity =>
        {
            entity.ToTable("price_lists", table =>
            {
                table.HasCheckConstraint("ck_price_lists_valid_dates", "valid_from <= valid_to");
                table.HasCheckConstraint("ck_price_lists_version_positive", "version >= 1");
            });

            entity.HasIndex(p => p.Code).IsUnique();
            entity.HasIndex(p => new { p.ContractId, p.ServiceCategory, p.Status });
            entity.HasIndex(p => p.VersionGroupId);

            entity.Property(p => p.Code).HasMaxLength(100).IsRequired();
            entity.Property(p => p.Name).HasMaxLength(256).IsRequired();
            entity.Property(p => p.ServiceCategory).HasMaxLength(100).IsRequired();
            entity.Property(p => p.Status).HasConversion<string>().HasMaxLength(30);
            entity.Property(p => p.RejectReason).HasMaxLength(1000);

            entity.HasMany(p => p.Items)
                .WithOne(i => i.PriceList)
                .HasForeignKey(i => i.PriceListId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PriceItem>(entity =>
        {
            entity.ToTable("price_items", table =>
            {
                table.HasCheckConstraint("ck_price_items_unit_price_non_negative", "unit_price >= 0");
            });

            entity.HasIndex(i => new { i.PriceListId, i.ServiceCode }).IsUnique();
            entity.Property(i => i.ServiceCode).HasMaxLength(50).IsRequired();
            entity.Property(i => i.ServiceName).HasMaxLength(256).IsRequired();
            entity.Property(i => i.Unit).HasMaxLength(50).IsRequired();
            entity.Property(i => i.UnitPrice).HasPrecision(18, 2);
        });
    }
}
