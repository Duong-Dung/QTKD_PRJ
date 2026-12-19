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

    [Fact]
    public async Task CreateNewVersionAsync_ShouldCloneItems_IncrementVersion_AndResetUsage()
    {
        await using var db = CreateDbContext();
        var contractLookup = new FakeContractLookup();
        var contractId = Guid.NewGuid();
        contractLookup.Add(new ContractLookupDto(
            contractId, "HD-2026-004", Guid.NewGuid(), "HĐ",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Approved", true, Guid.NewGuid()));

        var svc = new PricingService(db, contractLookup);
        var v1 = await svc.CreateAsync(new CreatePriceListRequest(
            contractId, "BG-VER-01", "BG v1", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m, 0.10m, 5m, "Giá gốc")]));

        var v1Entity = await db.PriceLists.FirstAsync(p => p.Id == v1.Id);
        v1Entity.Status = PriceListStatus.Effective;
        v1Entity.IsUsed = true;
        await db.SaveChangesAsync();

        var v2 = await svc.CreateNewVersionAsync(v1.Id, new CreatePriceListVersionRequest(
            null,
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 12, 31),
            null));

        Assert.Equal("BG-VER-01", v2.Code);
        Assert.Equal(2, v2.Version);
        Assert.Equal(v1.Id, v2.PreviousVersionId);
        Assert.Equal(PriceListStatus.Draft, v2.Status);
        Assert.False(v2.IsUsed);
        Assert.Single(v2.Items);
        Assert.Equal("BX_CONT_20", v2.Items[0].ServiceCode);
        Assert.Equal(850_000m, v2.Items[0].UnitPrice);
        Assert.Equal(5m, v2.Items[0].MinQuantity);

        var v3 = await svc.CreateNewVersionAsync(v1.Id, new CreatePriceListVersionRequest(
            "BG v3",
            new DateOnly(2026, 9, 1),
            new DateOnly(2026, 12, 31),
            null));
        Assert.Equal(3, v3.Version);
        Assert.Equal(v1.Id, v3.PreviousVersionId);
    }

    [Fact]
    public async Task ApproveAsync_ShouldRejectOverlappingDifferentChain_AndAllowSameChain()
    {
        await using var db = CreateDbContext();
        var contractLookup = new FakeContractLookup();
        var contractId = Guid.NewGuid();
        contractLookup.Add(new ContractLookupDto(
            contractId, "HD-2026-005", Guid.NewGuid(), "HĐ",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Approved", true, Guid.NewGuid()));

        var svc = new PricingService(db, contractLookup);
        var listA = await svc.CreateAsync(new CreatePriceListRequest(
            contractId, "BG-A", "Bảng giá A", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        await svc.SubmitAsync(listA.Id);
        await svc.ApproveAsync(listA.Id);

        // Chuyển A sang Effective để kiểm tra PRC-03 với chuỗi khác
        var entityA = await db.PriceLists.FirstAsync(p => p.Id == listA.Id);
        entityA.Status = PriceListStatus.Effective;
        await db.SaveChangesAsync();

        // Chuỗi khác chồng thời gian -> bị chặn (PRC-03)
        var listB = await svc.CreateAsync(new CreatePriceListRequest(
            contractId, "BG-B", "Bảng giá B chồng hiệu lực", "PORT_HANDLING",
            new DateOnly(2026, 6, 30), new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 900_000m)]));
        await svc.SubmitAsync(listB.Id);

        await Assert.ThrowsAsync<ConflictException>(() => svc.ApproveAsync(listB.Id));

        // Chuỗi khác nối tiếp không giao ngày -> cho phép duyệt
        var listC = await svc.CreateAsync(new CreatePriceListRequest(
            contractId, "BG-C", "Bảng giá C không chồng", "PORT_HANDLING",
            new DateOnly(2026, 7, 1), new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 900_000m)]));
        await svc.SubmitAsync(listC.Id);
        var approvedC = await svc.ApproveAsync(listC.Id);
        Assert.Equal(PriceListStatus.Approved, approvedC.Status);

        // Cùng chuỗi phiên bản với A -> cho phép duyệt (sẽ supersede A khi đến ngày hiệu lực)
        var listAv2 = await svc.CreateNewVersionAsync(listA.Id, new CreatePriceListVersionRequest(
            "Bảng giá A v2",
            new DateOnly(2026, 3, 1),
            new DateOnly(2026, 6, 30),
            null));
        await svc.SubmitAsync(listAv2.Id);
        var approvedAv2 = await svc.ApproveAsync(listAv2.Id);
        Assert.Equal(PriceListStatus.Approved, approvedAv2.Status);
    }

    [Fact]
    public async Task UpdateAndSubmitAsync_ShouldAllowRejected_AndMarkUsedBlocksEdit()
    {
        await using var db = CreateDbContext();
        var contractLookup = new FakeContractLookup();
        var contractId = Guid.NewGuid();
        contractLookup.Add(new ContractLookupDto(
            contractId, "HD-2026-006", Guid.NewGuid(), "HĐ",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Approved", true, Guid.NewGuid()));

        var svc = new PricingService(db, contractLookup);
        var created = await svc.CreateAsync(new CreatePriceListRequest(
            contractId, "BG-REJ", "BG bị từ chối", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        var entity = await db.PriceLists.FirstAsync(p => p.Id == created.Id);
        entity.Status = PriceListStatus.Rejected;
        await db.SaveChangesAsync();

        var edited = await svc.UpdateAsync(created.Id, new UpdatePriceListRequest(
            "BG đã sửa", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 880_000m)]));
        Assert.Equal("BG đã sửa", edited.Name);

        var resubmitted = await svc.SubmitAsync(created.Id);
        Assert.Equal(PriceListStatus.Submitted, resubmitted.Status);

        // PRC-06: Đang chờ duyệt (Submitted) không được sửa
        await Assert.ThrowsAsync<ConflictException>(() => svc.UpdateAsync(created.Id, new UpdatePriceListRequest(
            "BG sửa khi chờ duyệt", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 890_000m)])));

        // PRC-05: Đánh dấu đã sử dụng khi lập bảng thanh toán kỳ giao với hiệu lực bảng giá Effective
        entity.Status = PriceListStatus.Effective;
        await db.SaveChangesAsync();

        await svc.MarkContractPriceListsUsedAsync(contractId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28));
        Assert.True((await db.PriceLists.FirstAsync(p => p.Id == created.Id)).IsUsed);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => svc.UpdateAsync(created.Id, new UpdatePriceListRequest(
            "BG sửa sau khi dùng", "PORT_HANDLING",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 900_000m)])));
        Assert.Contains("hãy tạo phiên bản mới", ex.Message);
    }
}
