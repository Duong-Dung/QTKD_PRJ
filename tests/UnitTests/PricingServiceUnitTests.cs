using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Services;

namespace Qtkd.UnitTests;

public class PricingServiceUnitTests
{
    private static PricingDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<PricingDbContext>()
            .UseInMemoryDatabase($"PricingUnitTests_{Guid.NewGuid()}")
            .Options;

        var db = new PricingDbContext(options);

        var cat = new ServiceCategory
        {
            Id = Guid.NewGuid(),
            Code = "PORT_HANDLING",
            Name = "Bốc xếp & Khai thác cảng",
            DisplayOrder = 1,
            IsActive = true
        };
        var uom = new UnitOfMeasure
        {
            Id = Guid.NewGuid(),
            Code = "CONTAINER",
            Name = "Container",
            Symbol = "cont",
            IsActive = true
        };
        var svc = new ServiceCatalogItem
        {
            Id = Guid.NewGuid(),
            Code = "BX_CONT_20",
            Name = "Bốc xếp container 20ft tại cảng",
            ServiceCategoryId = cat.Id,
            UnitOfMeasureId = uom.Id,
            DefaultUnit = "Container",
            DefaultUnitPrice = 850_000m,
            VatRate = 0.10m,
            IsActive = true
        };

        db.ServiceCategories.Add(cat);
        db.UnitsOfMeasure.Add(uom);
        db.ServiceCatalogItems.Add(svc);
        db.SaveChanges();

        return db;
    }

    private sealed class FakeContractLookup : IContractLookupService
    {
        private readonly Dictionary<Guid, ContractLookupDto> _contracts = new();

        public void Add(ContractLookupDto dto) => _contracts[dto.Id] = dto;

        public Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default)
            => Task.FromResult(_contracts.GetValueOrDefault(contractId));
    }

    [Fact]
    public async Task CreateAsync_ShouldReject_WhenContractNotApproved()
    {
        await using var db = CreateDbContext();
        var contractLookup = new FakeContractLookup();
        var draftContractId = Guid.NewGuid();
        contractLookup.Add(new ContractLookupDto(
            draftContractId,
            "HD-2026-001",
            Guid.NewGuid(),
            "Hợp đồng nháp",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            "Draft",
            false,
            Guid.NewGuid()));

        var svc = new PricingService(db, contractLookup);

        await Assert.ThrowsAsync<ConflictException>(() => svc.CreateAsync(new CreatePriceListRequest(
            draftContractId,
            null,
            "Bảng giá test",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)])));
    }

    [Fact]
    public async Task CreateAsync_ShouldValidate_Dates_Duplicates_NegativePrice_And_Catalog()
    {
        await using var db = CreateDbContext();
        var contractLookup = new FakeContractLookup();
        var contractId = Guid.NewGuid();
        contractLookup.Add(new ContractLookupDto(
            contractId,
            "HD-2026-002",
            Guid.NewGuid(),
            "Hợp đồng đã duyệt",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            "Approved",
            true,
            Guid.NewGuid()));

        var svc = new PricingService(db, contractLookup);

        // PRC-02: ValidFrom > ValidTo
        await Assert.ThrowsAsync<ValidationAppException>(() => svc.CreateAsync(new CreatePriceListRequest(
            contractId, null, "BG lỗi ngày", "PORT_HANDLING",
            new DateOnly(2026, 6, 1), new DateOnly(2026, 5, 1),
            [new PriceItemRequest("BX_CONT_20", "Container", 100_000m)])));

        // Duplicate service in same price list
        await Assert.ThrowsAsync<ValidationAppException>(() => svc.CreateAsync(new CreatePriceListRequest(
            contractId, null, "BG trùng dịch vụ", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 1),
            [
                new PriceItemRequest("BX_CONT_20", "Container", 100_000m),
                new PriceItemRequest("BX_CONT_20", "Container", 200_000m)
            ])));

        // Negative UnitPrice
        await Assert.ThrowsAsync<ValidationAppException>(() => svc.CreateAsync(new CreatePriceListRequest(
            contractId, null, "BG giá âm", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 1),
            [new PriceItemRequest("BX_CONT_20", "Container", -500m)])));

        // Non-existent service
        await Assert.ThrowsAsync<ValidationAppException>(() => svc.CreateAsync(new CreatePriceListRequest(
            contractId, null, "BG dịch vụ lạ", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 1),
            [new PriceItemRequest("UNKNOWN_SVC", "Container", 1000m)])));
    }

    [Fact]
    public async Task UpdateAsync_ShouldAllowDraftOrRejected_AndBlockUsedOrApproved()
    {
        await using var db = CreateDbContext();
        var contractLookup = new FakeContractLookup();
        var contractId = Guid.NewGuid();
        contractLookup.Add(new ContractLookupDto(
            contractId, "HD-2026-003", Guid.NewGuid(), "HĐ",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Approved", true, Guid.NewGuid()));

        var svc = new PricingService(db, contractLookup);
        var created = await svc.CreateAsync(new CreatePriceListRequest(
            contractId, null, "BG v1", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        // Allowed while Draft
        var updated = await svc.UpdateAsync(created.Id, new UpdatePriceListRequest(
            "BG v1 Updated", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 900_000m)]));
        Assert.Equal("BG v1 Updated", updated.Name);

        // PRC-05: Used price list cannot be edited
        var entity = await db.PriceLists.FirstAsync(p => p.Id == created.Id);
        entity.IsUsed = true;
        await db.SaveChangesAsync();

        var exUsed = await Assert.ThrowsAsync<ConflictException>(() => svc.UpdateAsync(created.Id, new UpdatePriceListRequest(
            "BG v1 Blocked", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 950_000m)])));
        Assert.Contains("hãy tạo phiên bản mới", exUsed.Message);

        // PRC-06: Approved (non-Draft/Rejected) cannot be edited
        entity.IsUsed = false;
        entity.Status = PriceListStatus.Approved;
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<ConflictException>(() => svc.UpdateAsync(created.Id, new UpdatePriceListRequest(
            "BG v1 Blocked Status", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 950_000m)])));
    }
}
