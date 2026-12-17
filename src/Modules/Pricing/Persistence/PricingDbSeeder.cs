using Microsoft.EntityFrameworkCore;
using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.Persistence;

/// <summary>
/// Seed danh mục dịch vụ và đơn vị tính mẫu cho module Pricing (TASK-68).
/// </summary>
public static class PricingDbSeeder
{
    public static async Task SeedAsync(PricingDbContext context, CancellationToken ct = default)
    {
        var existingUnits = await context.Units.Select(u => u.Code).ToListAsync(ct);
        var defaultUnits = new List<UnitOfMeasure>
        {
            new() { Code = "container", Name = "Container", IsActive = true },
            new() { Code = "tấn", Name = "Tấn hàng", IsActive = true },
            new() { Code = "chuyến", Name = "Chuyến vận chuyển", IsActive = true },
            new() { Code = "ngày lưu kho", Name = "Ngày lưu kho", IsActive = true },
            new() { Code = "lượt", Name = "Lượt bốc xếp", IsActive = true }
        };

        var unitsToAdd = defaultUnits.Where(u => !existingUnits.Contains(u.Code, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unitsToAdd.Count > 0)
        {
            await context.Units.AddRangeAsync(unitsToAdd, ct);
            await context.SaveChangesAsync(ct);
        }

        var existingServices = await context.ServiceCatalog.Select(s => s.Code).ToListAsync(ct);
        var defaultServices = new List<ServiceCatalogItem>
        {
            new() { Code = "CONT", Name = "Nâng hạ / xử lý container", ServiceCategory = "Dịch vụ cảng", DefaultUnit = "container", IsActive = true },
            new() { Code = "TON", Name = "Vận chuyển hàng hóa theo tấn", ServiceCategory = "Vận tải", DefaultUnit = "tấn", IsActive = true },
            new() { Code = "TRIP", Name = "Chuyến vận chuyển đường bộ", ServiceCategory = "Vận tải", DefaultUnit = "chuyến", IsActive = true },
            new() { Code = "STORAGE_DAY", Name = "Lưu kho bãi theo ngày", ServiceCategory = "Kho bãi", DefaultUnit = "ngày lưu kho", IsActive = true },
            new() { Code = "HANDLING", Name = "Bốc xếp hàng hóa", ServiceCategory = "Dịch vụ cảng", DefaultUnit = "lượt", IsActive = true }
        };

        var servicesToAdd = defaultServices.Where(s => !existingServices.Contains(s.Code, StringComparer.OrdinalIgnoreCase)).ToList();
        if (servicesToAdd.Count > 0)
        {
            await context.ServiceCatalog.AddRangeAsync(servicesToAdd, ct);
            await context.SaveChangesAsync(ct);
        }
    }
}
