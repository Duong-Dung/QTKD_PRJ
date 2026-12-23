using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Payments.Services;

namespace Qtkd.UnitTests;

public class PaymentCalculatorUnitTests
{
    private static PaymentsDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseInMemoryDatabase($"PaymentCalculatorTests_{Guid.NewGuid()}")
            .Options;
        return new PaymentsDbContext(options);
    }

    private sealed class FakeContractLookup(ContractLookupDto? dto) : IContractLookupService
    {
        public Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default)
            => Task.FromResult(dto is not null && dto.Id == contractId ? dto : null);
    }

    private sealed class FakePeriodLookup(BillingPeriodLookupDto? dto) : IBillingPeriodLookupService
    {
        public Task<BillingPeriodLookupDto?> GetByIdAsync(Guid periodId, CancellationToken ct = default)
            => Task.FromResult(dto is not null && dto.Id == periodId ? dto : null);
    }

    private sealed class FakeProductionLookup(IReadOnlyList<ProductionBillingRecordDto> records) : IProductionRecordLookupService
    {
        public Task<IReadOnlyList<ProductionBillingRecordDto>> GetRecordsForPeriodAsync(
            Guid contractId,
            DateOnly fromDate,
            DateOnly toDate,
            CancellationToken ct = default)
        {
            IReadOnlyList<ProductionBillingRecordDto> filtered = records
                .Where(r => r.ContractId == contractId && r.OccurredOn >= fromDate && r.OccurredOn <= toDate)
                .ToList();
            return Task.FromResult(filtered);
        }
    }

    private sealed class FakePricingBillingLookup(
        IReadOnlyList<EffectivePriceItemDto> prices,
        IReadOnlyList<RequiredBillingServiceDto>? required = null) : IPricingBillingLookupService
    {
        public Task<IReadOnlyList<EffectivePriceItemDto>> GetEffectivePriceItemsAsync(
            Guid contractId,
            DateOnly fromDate,
            DateOnly toDate,
            CancellationToken ct = default)
        {
            IReadOnlyList<EffectivePriceItemDto> filtered = prices
                .Where(p => p.ValidFrom <= toDate && fromDate <= p.ValidTo)
                .ToList();
            return Task.FromResult(filtered);
        }

        public Task<IReadOnlyList<RequiredBillingServiceDto>> GetRequiredBillingServicesAsync(CancellationToken ct = default)
            => Task.FromResult(required ?? []);
    }

    private sealed class FakePricingUsageTracker : IPricingUsageTracker
    {
        public List<Guid> MarkedPriceListIds { get; } = [];

        public Task MarkContractPriceListsUsedAsync(Guid contractId, DateOnly fromDate, DateOnly toDate, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task MarkPriceListsUsedAsync(IReadOnlyCollection<Guid> priceListIds, CancellationToken ct = default)
        {
            MarkedPriceListIds.AddRange(priceListIds);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void Calculate_Example1_StandardIntegerQuantities_ShouldGroupAndRoundCorrectly()
    {
        var calculator = new PaymentCalculator();
        var contractId = Guid.NewGuid();
        var plId = Guid.NewGuid();
        var svc1 = Guid.NewGuid();
        var svc2 = Guid.NewGuid();
        var uom = Guid.NewGuid();

        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svc1, uom, "BX_CONT_20", "Container", new DateOnly(2026, 1, 5), 10m),
            new(Guid.NewGuid(), contractId, svc1, uom, "BX_CONT_20", "Container", new DateOnly(2026, 1, 18), 5m),
            new(Guid.NewGuid(), contractId, svc2, uom, "BX_CONT_40", "Container", new DateOnly(2026, 1, 20), 4m)
        };

        var prices = new List<EffectivePriceItemDto>
        {
            new(plId, "BG-01", 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), svc1, uom, "BX_CONT_20", "Bốc xếp 20ft", "Container", 850_000m, 0.10m),
            new(plId, "BG-01", 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), svc2, uom, "BX_CONT_40", "Bốc xếp 40ft", "Container", 1_250_000m, 0.10m)
        };

        var result = calculator.Calculate(records, prices);

        Assert.Equal(2, result.Lines.Count);
        var line20 = result.Lines.Single(l => l.ServiceCode == "BX_CONT_20");
        Assert.Equal(15m, line20.Quantity);
        Assert.Equal(12_750_000m, line20.Amount);

        var line40 = result.Lines.Single(l => l.ServiceCode == "BX_CONT_40");
        Assert.Equal(4m, line40.Quantity);
        Assert.Equal(5_000_000m, line40.Amount);

        Assert.Equal(17_750_000m, result.TotalAmount);
        Assert.Equal(1_775_000m, result.VatAmount);
        Assert.Equal(19_525_000m, result.GrandTotal);
        Assert.Contains(plId, result.UsedPriceListIds);
    }

    [Fact]
    public void Calculate_Example2_FractionalQuantities_ShouldRoundLineAndVatToTenDong()
    {
        var calculator = new PaymentCalculator();
        var contractId = Guid.NewGuid();
        var plId = Guid.NewGuid();
        var svc = Guid.NewGuid();
        var uom = Guid.NewGuid();

        // 123,456 * 1.254 = 154,813.824 -> làm tròn đến 10 đồng = 154,810
        // VAT 10% = 15,481 -> làm tròn đến 10 đồng = 15,480
        // Tổng = 170,290
        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svc, uom, "LUU_KHO", "Tấn", new DateOnly(2026, 2, 10), 1.254m)
        };

        var prices = new List<EffectivePriceItemDto>
        {
            new(plId, "BG-02", 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), svc, uom, "LUU_KHO", "Lưu kho bãi", "Tấn", 123_456m, 0.10m)
        };

        var result = calculator.Calculate(records, prices);

        Assert.Single(result.Lines);
        Assert.Equal(154_810m, result.Lines[0].Amount);
        Assert.Equal(154_810m, result.TotalAmount);
        Assert.Equal(15_480m, result.VatAmount);
        Assert.Equal(170_290m, result.GrandTotal);
    }

    [Fact]
    public void Calculate_Example3_MidPeriodPriceChange_ShouldSplitByUnitPriceAndRoundAwayFromZero()
    {
        var calculator = new PaymentCalculator();
        var contractId = Guid.NewGuid();
        var plV1 = Guid.NewGuid();
        var plV2 = Guid.NewGuid();
        var svc = Guid.NewGuid();
        var uom = Guid.NewGuid();

        // Nửa đầu tháng (v1): 100,005 * 1 = 100,005 -> làm tròn đến 10đ (AwayFromZero) = 100,010
        // Nửa cuối tháng (v2): 200,000 * 2.5 = 500,000
        // Tiền hàng = 600,010; VAT 10% = 60,001 -> làm tròn đến 10đ = 60,000; Tổng = 660,010
        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svc, uom, "VAN_CHUYEN", "Chuyến", new DateOnly(2026, 3, 5), 1m),
            new(Guid.NewGuid(), contractId, svc, uom, "VAN_CHUYEN", "Chuyến", new DateOnly(2026, 3, 20), 2.5m)
        };

        var prices = new List<EffectivePriceItemDto>
        {
            new(plV1, "BG-03", 1, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 15), svc, uom, "VAN_CHUYEN", "Vận chuyển", "Chuyến", 100_005m, 0.10m),
            new(plV2, "BG-03", 2, new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 31), svc, uom, "VAN_CHUYEN", "Vận chuyển", "Chuyến", 200_000m, 0.10m)
        };

        var result = calculator.Calculate(records, prices);

        Assert.Equal(2, result.Lines.Count);
        Assert.Equal(100_010m, result.Lines.Single(l => l.UnitPrice == 100_005m).Amount);
        Assert.Equal(500_000m, result.Lines.Single(l => l.UnitPrice == 200_000m).Amount);
        Assert.Equal(600_010m, result.TotalAmount);
        Assert.Equal(60_000m, result.VatAmount);
        Assert.Equal(660_010m, result.GrandTotal);
        Assert.Equal(2, result.UsedPriceListIds.Count);
    }

    [Fact]
    public async Task CreateAsync_ShouldEnforceAccountantOwner_Duplicate409_RequiredLines_AndMarkPriceListUsed()
    {
        await using var db = CreateDbContext();
        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var accountantId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var priceListId = Guid.NewGuid();
        var svcId = Guid.NewGuid();
        var uomId = Guid.NewGuid();

        var contractDto = new ContractLookupDto(
            contractId, "HD-2026-088", Guid.NewGuid(), "HĐ Dịch vụ",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Active", true, Guid.NewGuid(), accountantId);

        var periodDto = new BillingPeriodLookupDto(
            periodId, contractId, "2026-01", "Kỳ 01/2026",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), true);

        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svcId, uomId, "BX_CONT_20", "Container", new DateOnly(2026, 1, 12), 10m)
        };
        var prices = new List<EffectivePriceItemDto>
        {
            new(priceListId, "BG-88", 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), svcId, uomId, "BX_CONT_20", "Bốc xếp 20ft", "Container", 500_000m, 0.10m)
        };
        var required = new List<RequiredBillingServiceDto>
        {
            new(svcId, "BX_CONT_20", "Bốc xếp 20ft")
        };

        var usageTracker = new FakePricingUsageTracker();
        var svc = new PaymentStatementService(
            db,
            new FakeContractLookup(contractDto),
            new FakePeriodLookup(periodDto),
            usageTracker,
            null,
            new FakeProductionLookup(records),
            new FakePricingBillingLookup(prices, required));

        var preview = await svc.PreviewAsync(contractId, periodId, accountantId);
        Assert.Equal(5_000_000m, preview.TotalAmount);
        Assert.Equal(500_000m, preview.VatAmount);
        Assert.Equal(5_500_000m, preview.GrandTotal);
        Assert.Single(preview.Lines);
        Assert.Empty(await db.Statements.ToListAsync());
        await Assert.ThrowsAsync<ForbiddenException>(() => svc.PreviewAsync(contractId, periodId, otherUserId));

        // Sai Kế toán phụ trách -> 403 Forbidden
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            svc.CreateAsync(new CreatePaymentStatementRequest(contractId, periodId), null, CancellationToken.None, otherUserId));

        // Đúng Kế toán phụ trách -> 201 Created, tính đúng snapshot + đánh dấu IsUsed
        var created = await svc.CreateAsync(
            new CreatePaymentStatementRequest(contractId, periodId),
            accountantId.ToString(),
            CancellationToken.None,
            accountantId);

        Assert.Equal(5_000_000m, created.TotalAmount);
        Assert.Equal(500_000m, created.VatAmount);
        Assert.Equal(5_500_000m, created.GrandTotal);
        Assert.Single(usageTracker.MarkedPriceListIds);
        Assert.Equal(priceListId, usageTracker.MarkedPriceListIds[0]);

        // Tạo trùng kỳ đang hoạt động -> 409 kèm mã và trạng thái
        var dupEx = await Assert.ThrowsAsync<ConflictException>(() =>
            svc.CreateAsync(new CreatePaymentStatementRequest(contractId, periodId), null, CancellationToken.None, accountantId));
        Assert.Contains(created.StatementNumber, dupEx.Message);
        Assert.Contains("Calculated", dupEx.Message);
        var duplicatePreview = await Assert.ThrowsAsync<ConflictException>(() =>
            svc.PreviewAsync(contractId, periodId, accountantId));
        Assert.Contains(created.StatementNumber, duplicatePreview.Message);

        // PAY-04: Thiếu dòng dịch vụ bắt buộc
        var period2Id = Guid.NewGuid();
        var missingReqSvc = new PaymentStatementService(
            db,
            new FakeContractLookup(contractDto),
            new FakePeriodLookup(new BillingPeriodLookupDto(period2Id, contractId, "2026-02", "Kỳ 02/2026", new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28), true)),
            usageTracker,
            null,
            new FakeProductionLookup([new(Guid.NewGuid(), contractId, svcId, uomId, "BX_CONT_20", "Container", new DateOnly(2026, 2, 5), 2m)]),
            new FakePricingBillingLookup(prices, [new(Guid.NewGuid(), "SVC_REQUIRED", "Dịch vụ bắt buộc")]));

        await Assert.ThrowsAsync<ValidationAppException>(() =>
            missingReqSvc.CreateAsync(
                new CreatePaymentStatementRequest(contractId, period2Id),
                null,
                CancellationToken.None,
                accountantId));
    }
}
