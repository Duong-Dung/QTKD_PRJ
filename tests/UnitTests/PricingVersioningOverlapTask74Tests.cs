using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Services;

namespace Qtkd.UnitTests;

[Trait("Task", "74")]
public class PricingVersioningOverlapTask74Tests
{
    private static PricingDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<PricingDbContext>()
            .UseInMemoryDatabase($"PricingTask74_{Guid.NewGuid()}")
            .Options;

        var db = new PricingDbContext(options);

        var catPort = new ServiceCategory
        {
            Id = Guid.NewGuid(),
            Code = "PORT_HANDLING",
            Name = "Bốc xếp & Khai thác cảng",
            DisplayOrder = 1,
            IsActive = true
        };
        var catWarehouse = new ServiceCategory
        {
            Id = Guid.NewGuid(),
            Code = "WAREHOUSING",
            Name = "Kho bãi & Lưu kho",
            DisplayOrder = 2,
            IsActive = true
        };
        var uomCont = new UnitOfMeasure
        {
            Id = Guid.NewGuid(),
            Code = "CONTAINER",
            Name = "Container",
            Symbol = "cont",
            IsActive = true
        };
        var uomPallet = new UnitOfMeasure
        {
            Id = Guid.NewGuid(),
            Code = "PALLET",
            Name = "Pallet",
            Symbol = "plt",
            IsActive = true
        };

        db.ServiceCategories.AddRange(catPort, catWarehouse);
        db.UnitsOfMeasure.AddRange(uomCont, uomPallet);
        db.ServiceCatalogItems.AddRange(
            new ServiceCatalogItem
            {
                Id = Guid.NewGuid(),
                Code = "BX_CONT_20",
                Name = "Bốc xếp container 20ft",
                ServiceCategoryId = catPort.Id,
                UnitOfMeasureId = uomCont.Id,
                DefaultUnit = "Container",
                DefaultUnitPrice = 850_000m,
                VatRate = 0.10m,
                IsActive = true
            },
            new ServiceCatalogItem
            {
                Id = Guid.NewGuid(),
                Code = "LK_PALLET",
                Name = "Lưu kho theo pallet",
                ServiceCategoryId = catWarehouse.Id,
                UnitOfMeasureId = uomPallet.Id,
                DefaultUnit = "Pallet",
                DefaultUnitPrice = 120_000m,
                VatRate = 0.08m,
                IsActive = true
            });

        db.SaveChanges();
        return db;
    }

    private sealed class FakeContractLookup : IContractLookupService
    {
        private readonly Dictionary<Guid, ContractLookupDto> _contracts = new();

        public ContractLookupDto AddApproved(Guid? id = null, string? code = null)
        {
            var contractId = id ?? Guid.NewGuid();
            var dto = new ContractLookupDto(
                contractId,
                code ?? $"HD-T74-{contractId.ToString("N")[..6].ToUpperInvariant()}",
                Guid.NewGuid(),
                "Hợp đồng kiểm thử TASK-74",
                new DateOnly(2026, 1, 1),
                new DateOnly(2026, 12, 31),
                "Active",
                true,
                Guid.NewGuid());
            _contracts[contractId] = dto;
            return dto;
        }

        public Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default)
            => Task.FromResult(_contracts.GetValueOrDefault(contractId));
    }

    [Fact]
    public async Task OverlapBoundary_AdjacentDates_ShouldBeAllowed()
    {
        await using var db = CreateDbContext();
        var lookup = new FakeContractLookup();
        var contract = lookup.AddApproved();
        var svc = new PricingService(db, lookup);
        var transition = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        var plJan = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            "BG-ADJ-01",
            "Bảng giá tháng 1",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        await svc.ApproveAsync(plJan.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 1, 15));

        // Liền kề ngày: kết thúc 31/01, bảng mới bắt đầu 01/02 -> KHÔNG chồng hiệu lực
        var overlap = await svc.CheckOverlapAsync(
            contract.Id,
            "PORT_HANDLING",
            new DateOnly(2026, 2, 1),
            new DateOnly(2026, 2, 28));

        Assert.False(overlap.HasOverlap);
        Assert.Empty(overlap.ConflictingPriceLists);

        var plFeb = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            "BG-ADJ-02",
            "Bảng giá tháng 2",
            "PORT_HANDLING",
            new DateOnly(2026, 2, 1),
            new DateOnly(2026, 2, 28),
            [new PriceItemRequest("BX_CONT_20", "Container", 900_000m)]));

        var approvedFeb = await svc.ApproveAsync(plFeb.Id);
        Assert.Equal(PriceListStatus.Approved, approvedFeb.Status);
    }

    [Theory]
    [InlineData(2026, 1, 31, 2026, 2, 28)] // Chạm đúng ngày kết thúc (31/01)
    [InlineData(2026, 1, 1, 2026, 1, 1)]   // Trùng đúng ngày bắt đầu (01/01)
    [InlineData(2026, 1, 15, 2026, 1, 15)] // Cùng một ngày nằm giữa khoảng hiệu lực
    [InlineData(2026, 1, 1, 2026, 1, 31)]  // Trùng toàn bộ khoảng hiệu lực
    public async Task OverlapBoundary_SameOrTouchingDay_ShouldBeRejected(
        int fromYear, int fromMonth, int fromDay,
        int toYear, int toMonth, int toDay)
    {
        await using var db = CreateDbContext();
        var lookup = new FakeContractLookup();
        var contract = lookup.AddApproved();
        var svc = new PricingService(db, lookup);
        var transition = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        var pl1 = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            "BG-SAME-01",
            "Bảng giá gốc",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        await svc.ApproveAsync(pl1.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 1, 10));

        var candidateFrom = new DateOnly(fromYear, fromMonth, fromDay);
        var candidateTo = new DateOnly(toYear, toMonth, toDay);

        var overlap = await svc.CheckOverlapAsync(contract.Id, "PORT_HANDLING", candidateFrom, candidateTo);
        Assert.True(overlap.HasOverlap);
        Assert.Single(overlap.ConflictingPriceLists);
        Assert.Equal(pl1.Id, overlap.ConflictingPriceLists[0].Id);

        var pl2 = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            "BG-SAME-02",
            "Bảng giá chồng ngày biên",
            "PORT_HANDLING",
            candidateFrom,
            candidateTo,
            [new PriceItemRequest("BX_CONT_20", "Container", 880_000m)]));

        var ex = await Assert.ThrowsAsync<ConflictException>(() => svc.ApproveAsync(pl2.Id));
        Assert.Contains("chồng", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OverlapBoundary_DifferentServiceCategory_SameContract_ShouldBeAllowed()
    {
        await using var db = CreateDbContext();
        var lookup = new FakeContractLookup();
        var contract = lookup.AddApproved();
        var svc = new PricingService(db, lookup);
        var transition = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        var plPort = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            "BG-CAT-PORT",
            "Bảng giá bốc xếp",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        await svc.ApproveAsync(plPort.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 2, 1));

        // Khác loại dịch vụ (WAREHOUSING) cùng hợp đồng và cùng khoảng ngày -> hợp lệ
        var overlap = await svc.CheckOverlapAsync(
            contract.Id,
            "WAREHOUSING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 6, 30));

        Assert.False(overlap.HasOverlap);

        var plWarehouse = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            "BG-CAT-WH",
            "Bảng giá kho bãi",
            "WAREHOUSING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 6, 30),
            [new PriceItemRequest("LK_PALLET", "Pallet", 120_000m)]));

        await svc.ApproveAsync(plWarehouse.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 2, 1));

        var portState = await svc.GetByIdAsync(plPort.Id);
        var whState = await svc.GetByIdAsync(plWarehouse.Id);
        Assert.Equal(PriceListStatus.Effective, portState.Status);
        Assert.Equal(PriceListStatus.Effective, whState.Status);
    }

    [Fact]
    public async Task OverlapBoundary_DifferentContract_SameCategoryAndDates_ShouldBeAllowed()
    {
        await using var db = CreateDbContext();
        var lookup = new FakeContractLookup();
        var contractA = lookup.AddApproved(code: "HD-T74-A");
        var contractB = lookup.AddApproved(code: "HD-T74-B");
        var svc = new PricingService(db, lookup);
        var transition = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        var plA = await svc.CreateAsync(new CreatePriceListRequest(
            contractA.Id,
            "BG-CTA-01",
            "Bảng giá HĐ A",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        await svc.ApproveAsync(plA.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 2, 1));

        // Khác hợp đồng, cùng nhóm dịch vụ, cùng ngày -> hợp lệ
        var overlapB = await svc.CheckOverlapAsync(
            contractB.Id,
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 6, 30));

        Assert.False(overlapB.HasOverlap);

        var plB = await svc.CreateAsync(new CreatePriceListRequest(
            contractB.Id,
            "BG-CTB-01",
            "Bảng giá HĐ B",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 870_000m)]));

        await svc.ApproveAsync(plB.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 2, 1));

        Assert.Equal(PriceListStatus.Effective, (await svc.GetByIdAsync(plA.Id)).Status);
        Assert.Equal(PriceListStatus.Effective, (await svc.GetByIdAsync(plB.Id)).Status);
    }

    [Fact]
    public async Task UsedPriceList_ShouldBlockUpdateAndDelete_WithCreateNewVersionMessage()
    {
        await using var db = CreateDbContext();
        var lookup = new FakeContractLookup();
        var contract = lookup.AddApproved();
        var svc = new PricingService(db, lookup);
        var transition = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        var pl = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            "BG-USED-01",
            "Bảng giá đã sử dụng",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 6, 30),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        await svc.ApproveAsync(pl.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 2, 1));

        // Đánh dấu bảng giá đã dùng để lập bảng thanh toán
        await svc.MarkContractPriceListsUsedAsync(contract.Id, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28));

        var loaded = await svc.GetByIdAsync(pl.Id);
        Assert.True(loaded.IsUsed);

        var updateEx = await Assert.ThrowsAsync<ConflictException>(() => svc.UpdateAsync(
            pl.Id,
            new UpdatePriceListRequest(
                "Cố sửa bảng giá đã dùng",
                "PORT_HANDLING",
                new DateOnly(2026, 1, 1),
                new DateOnly(2026, 6, 30),
                [new PriceItemRequest("BX_CONT_20", "Container", 999_000m)])));

        Assert.Contains("hãy tạo phiên bản mới", updateEx.Message, StringComparison.OrdinalIgnoreCase);

        var deleteEx = await Assert.ThrowsAsync<ConflictException>(() => svc.DeleteAsync(pl.Id));
        Assert.Contains("đã được sử dụng", deleteEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NewVersionActivation_ShouldSupersedeOldEffectiveVersion()
    {
        await using var db = CreateDbContext();
        var lookup = new FakeContractLookup();
        var contract = lookup.AddApproved();
        var svc = new PricingService(db, lookup);
        var transition = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        var v1 = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            "BG-VER-01",
            "Bảng giá v1",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));

        await svc.ApproveAsync(v1.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 2, 1));
        await svc.MarkContractPriceListsUsedAsync(contract.Id, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28));

        // Tạo phiên bản mới v2 (cùng chuỗi, cùng khoảng ngày hoặc điều chỉnh giá)
        var v2 = await svc.CreateNewVersionAsync(v1.Id, new CreatePriceListVersionRequest(
            "Bảng giá v2 - điều chỉnh giá",
            new DateOnly(2026, 3, 1),
            new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 920_000m)],
            "Điều chỉnh đơn giá từ tháng 3/2026"));

        Assert.Equal(2, v2.Version);
        Assert.Equal(v1.Id, v2.PreviousVersionId);
        Assert.Equal(PriceListStatus.Draft, v2.Status);
        Assert.False(v2.IsUsed);

        // Duyệt v2 (không bị chặn chồng với v1 cùng chuỗi)
        await svc.SubmitAsync(v2.Id);
        var approvedV2 = await svc.ApproveAsync(v2.Id);
        Assert.Equal(PriceListStatus.Approved, approvedV2.Status);

        // Kích hoạt v2 vào ngày hiệu lực -> v1 tự động chuyển Superseded, v2 chuyển Effective
        var changed = await transition.ExecuteAsync(new DateOnly(2026, 3, 1));
        Assert.True(changed >= 2);

        var v1After = await svc.GetByIdAsync(v1.Id);
        var v2After = await svc.GetByIdAsync(v2.Id);

        Assert.Equal(PriceListStatus.Superseded, v1After.Status);
        Assert.Equal(PriceListStatus.Effective, v2After.Status);

        var versions = await svc.GetVersionsAsync(v2.Id);
        Assert.Equal(2, versions.Count);
        Assert.Equal(2, versions[0].Version);
        Assert.Equal(1, versions[1].Version);
    }
}
