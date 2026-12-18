using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Production.Entities;

namespace Qtkd.Modules.Production.Persistence;

public class ProductionDbContext(DbContextOptions<ProductionDbContext> options) : ModuleDbContext(options)
{
    public DbSet<ProductionRecord> Records => Set<ProductionRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("public");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ProductionDbContext).Assembly);
    }
}
