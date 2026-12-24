using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Payments.Services;

namespace Qtkd.UnitTests;

[Trait("Task", "90")]
public sealed class PaymentCalculationTask90Tests
{
    private static PaymentsDbContext CreatePaymentsDb()
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseInMemoryDatabase($"PaymentTask90_{Guid.NewGuid()}")
            .Options;
        return new PaymentsDbContext(options);
    }

    private sealed class StubContractLookup(ContractLookupDto? contract) : IContractLookupService
    {
        public Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default)
            => Task.FromResult(contract is not null && contract.Id == contractId ? contract : null);
    }

    private sealed class StubPeriodLookup(params BillingPeriodLookupDto[] periods) : IBillingPeriodLookupService
    {
        private readonly Dictionary<Guid, BillingPeriodLookupDto> _map = periods.ToDictionary(p => p.Id);

        public Task<BillingPeriodLookupDto?> GetByIdAsync(Guid periodId, CancellationToken ct = default)
            => Task.FromResult(_map.GetValueOrDefault(periodId));
    }

    private sealed class StubProductionLookup(IReadOnlyList<ProductionBillingRecordDto> allRecords)
        : IProductionRecordLookupService
    {
        public Task<IReadOnlyList<ProductionBillingRecordDto>> GetRecordsForPeriodAsync(
            Guid contractId,
            DateOnly fromDate,
            DateOnly toDate,
            CancellationToken ct = default)
        {
            IReadOnlyList<ProductionBillingRecordDto> matched = allRecords
                .Where(r => r.ContractId == contractId && r.OccurredOn >= fromDate && r.OccurredOn <= toDate)
                .OrderBy(r => r.OccurredOn)
                .ToList();
            return Task.FromResult(matched);
        }
    }

    private sealed class MutablePricingLookup : IPricingBillingLookupService
    {
        public List<EffectivePriceItemDto> Prices { get; set; } = [];
        public List<RequiredBillingServiceDto> RequiredServices { get; set; } = [];

        public Task<IReadOnlyList<EffectivePriceItemDto>> GetEffectivePriceItemsAsync(
            Guid contractId,
            DateOnly fromDate,
            DateOnly toDate,
            CancellationToken ct = default)
        {
            IReadOnlyList<EffectivePriceItemDto> matched = Prices
                .Where(p => p.ValidFrom <= toDate && fromDate <= p.ValidTo)
                .ToList();
            return Task.FromResult(matched);
        }

        public Task<IReadOnlyList<RequiredBillingServiceDto>> GetRequiredBillingServicesAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RequiredBillingServiceDto>>(RequiredServices);
    }

    private sealed class RecordingPricingUsageTracker : IPricingUsageTracker
    {
        public HashSet<Guid> UsedPriceListIds { get; } = [];

        public Task MarkContractPriceListsUsedAsync(Guid contractId, DateOnly fromDate, DateOnly toDate, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task MarkPriceListsUsedAsync(IReadOnlyCollection<Guid> priceListIds, CancellationToken ct = default)
        {
            foreach (var id in priceListIds) UsedPriceListIds.Add(id);
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(1_234_567, 1_234_570)] // Ví dụ đề bài: 1.234.567 -> 1.234.570
    [InlineData(1_234_564, 1_234_560)] // Dưới 5 làm tròn xuống hàng chục
    [InlineData(1_234_565, 1_234_570)] // Đúng 5 làm tròn lên (AwayFromZero)
    [InlineData(1_234_560, 1_234_560)] // Đã chẵn chục
    [InlineData(154_813.824, 154_810)] // Số thập phân
    public void RoundToTenDong_ShouldRoundExamplesAccurately(decimal input, decimal expected)
    {
        Assert.Equal(expected, PaymentCalculator.RoundToTenDong(input));
    }

    [Fact]
    public void Calculate_SpecExample_1234567Dong_WithVat10Percent_ShouldRoundLineAndVatToTenDong()
    {
        var calculator = new PaymentCalculator();
        var contractId = Guid.NewGuid();
        var plId = Guid.NewGuid();
        var svcId = Guid.NewGuid();
        var uomId = Guid.NewGuid();

        // Thành tiền gốc = 1,234,567 * 1 = 1,234,567 -> làm tròn 10đ = 1,234,570
        // VAT 10% = 123,457 -> làm tròn 10đ = 123,460
        // Tổng cộng = 1,234,570 + 123,460 = 1,358,030
        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svcId, uomId, "SVC_SPEC", "Chuyến", new DateOnly(2026, 3, 10), 1m)
        };
        var prices = new List<EffectivePriceItemDto>
        {
            new(plId, "BG-SPEC", 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
                svcId, uomId, "SVC_SPEC", "Dịch vụ kiểm thử làm tròn", "Chuyến", 1_234_567m, 0.10m)
        };

        var result = calculator.Calculate(records, prices);

        Assert.Single(result.Lines);
        Assert.Equal(1_234_570m, result.Lines[0].Amount);
        Assert.Equal(1_234_570m, result.TotalAmount);
        Assert.Equal(123_460m, result.VatAmount);
        Assert.Equal(1_358_030m, result.GrandTotal);
    }

    [Fact]
    public void Calculate_MidPeriodPriceChangeAndMultipleServices_ShouldSplitByEffectiveDateAndComputeVat10()
    {
        var calculator = new PaymentCalculator();
        var contractId = Guid.NewGuid();
        var plEarly = Guid.NewGuid();
        var plLate = Guid.NewGuid();
        var svcCont = Guid.NewGuid();
        var svcStorage = Guid.NewGuid();
        var uomCont = Guid.NewGuid();
        var uomTon = Guid.NewGuid();

        // Giá đổi giữa kỳ tháng 3/2026:
        // - 01/03..15/03: BX_CONT_20 = 800,000 (3 + 2 = 5 cont -> 4,000,000)
        // - 16/03..31/03: BX_CONT_20 = 900,000 (4 cont -> 3,600,000)
        // - 01/03..31/03: LUU_KHO = 123,456.7 (10 tấn -> 1,234,567 -> tròn 10đ = 1,234,570)
        // Tổng tiền hàng = 4,000,000 + 3,600,000 + 1,234,570 = 8,834,570
        // VAT 10% = 883,457 -> tròn 10đ = 883,460
        // Tổng thanh toán = 9,718,030
        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svcCont, uomCont, "BX_CONT_20", "Container", new DateOnly(2026, 3, 5), 3m),
            new(Guid.NewGuid(), contractId, svcCont, uomCont, "BX_CONT_20", "Container", new DateOnly(2026, 3, 15), 2m),
            new(Guid.NewGuid(), contractId, svcCont, uomCont, "BX_CONT_20", "Container", new DateOnly(2026, 3, 16), 4m),
            new(Guid.NewGuid(), contractId, svcStorage, uomTon, "LUU_KHO", "Tấn", new DateOnly(2026, 3, 20), 10m)
        };

        var prices = new List<EffectivePriceItemDto>
        {
            new(plEarly, "BG-01", 1, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 15),
                svcCont, uomCont, "BX_CONT_20", "Bốc xếp container 20ft", "Container", 800_000m, 0.10m),
            new(plLate, "BG-02", 2, new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 31),
                svcCont, uomCont, "BX_CONT_20", "Bốc xếp container 20ft", "Container", 900_000m, 0.10m),
            new(plEarly, "BG-01", 1, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31),
                svcStorage, uomTon, "LUU_KHO", "Lưu kho theo tấn", "Tấn", 123_456.7m, 0.10m)
        };

        var result = calculator.Calculate(records, prices);

        Assert.Equal(3, result.Lines.Count);
        Assert.Equal(5m, result.Lines.Single(l => l.ServiceCode == "BX_CONT_20" && l.UnitPrice == 800_000m).Quantity);
        Assert.Equal(4_000_000m, result.Lines.Single(l => l.ServiceCode == "BX_CONT_20" && l.UnitPrice == 800_000m).Amount);
        Assert.Equal(4m, result.Lines.Single(l => l.ServiceCode == "BX_CONT_20" && l.UnitPrice == 900_000m).Quantity);
        Assert.Equal(3_600_000m, result.Lines.Single(l => l.ServiceCode == "BX_CONT_20" && l.UnitPrice == 900_000m).Amount);
        Assert.Equal(1_234_570m, result.Lines.Single(l => l.ServiceCode == "LUU_KHO").Amount);

        Assert.Equal(8_834_570m, result.TotalAmount);
        Assert.Equal(883_460m, result.VatAmount);
        Assert.Equal(9_718_030m, result.GrandTotal);
        Assert.Contains(plEarly, result.UsedPriceListIds);
        Assert.Contains(plLate, result.UsedPriceListIds);
    }

    [Fact]
    public async Task CreateAsync_ExpiredContract_ShouldFailWithPay01Conflict()
    {
        await using var db = CreatePaymentsDb();
        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var accountantId = Guid.NewGuid();

        var expiredContract = new ContractLookupDto(
            contractId, "HD-EXP-01", Guid.NewGuid(), "HĐ đã hết hạn",
            new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31),
            "Expired", false, Guid.NewGuid(), accountantId);
        var closedPeriod = new BillingPeriodLookupDto(
            periodId, contractId, "KY-2025-12", "Kỳ 12/2025",
            new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31), true);

        var service = new PaymentStatementService(
            db,
            new StubContractLookup(expiredContract),
            new StubPeriodLookup(closedPeriod));

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateAsync(new CreatePaymentStatementRequest(contractId, periodId), "kt1", CancellationToken.None, accountantId));

        Assert.Contains("PAY-01", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateAsync_NoEffectivePriceListInPeriod_ShouldFailWithPay01Conflict()
    {
        await using var db = CreatePaymentsDb();
        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var accountantId = Guid.NewGuid();
        var svcId = Guid.NewGuid();
        var uomId = Guid.NewGuid();

        var contract = new ContractLookupDto(
            contractId, "HD-NOPRICE", Guid.NewGuid(), "HĐ hiệu lực",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Active", true, Guid.NewGuid(), accountantId);
        var closedPeriod = new BillingPeriodLookupDto(
            periodId, contractId, "KY-2026-03", "Kỳ 03/2026",
            new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), true);

        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svcId, uomId, "BX_CONT_20", "Container", new DateOnly(2026, 3, 10), 5m)
        };
        var emptyPricing = new MutablePricingLookup { Prices = [] };

        var service = new PaymentStatementService(
            db,
            new StubContractLookup(contract),
            new StubPeriodLookup(closedPeriod),
            productionRecordLookup: new StubProductionLookup(records),
            pricingBillingLookup: emptyPricing);

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateAsync(new CreatePaymentStatementRequest(contractId, periodId), "kt1", CancellationToken.None, accountantId));

        Assert.Contains("PAY-01", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateAsync_UnclosedPeriod_ShouldFailWithPay02Conflict()
    {
        await using var db = CreatePaymentsDb();
        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var accountantId = Guid.NewGuid();

        var contract = new ContractLookupDto(
            contractId, "HD-OPEN", Guid.NewGuid(), "HĐ hiệu lực",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Active", true, Guid.NewGuid(), accountantId);
        var openPeriod = new BillingPeriodLookupDto(
            periodId, contractId, "KY-2026-04", "Kỳ 04/2026 chưa chốt",
            new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30), false);

        var service = new PaymentStatementService(
            db,
            new StubContractLookup(contract),
            new StubPeriodLookup(openPeriod));

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateAsync(new CreatePaymentStatementRequest(contractId, periodId), "kt1", CancellationToken.None, accountantId));

        Assert.Contains("PAY-02", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateAsync_ShouldExcludeProductionFromUnclosedPeriodOutsideClosedRange()
    {
        await using var db = CreatePaymentsDb();
        var contractId = Guid.NewGuid();
        var closedPeriodId = Guid.NewGuid();
        var accountantId = Guid.NewGuid();
        var plId = Guid.NewGuid();
        var svcId = Guid.NewGuid();
        var uomId = Guid.NewGuid();

        var contract = new ContractLookupDto(
            contractId, "HD-SCOPE", Guid.NewGuid(), "HĐ hiệu lực",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Active", true, Guid.NewGuid(), accountantId);
        // Kỳ 03/2026 đã chốt; sản lượng ngày 05/04 thuộc kỳ 04/2026 chưa chốt -> KHÔNG được tính vào kỳ 03!
        var closedMarch = new BillingPeriodLookupDto(
            closedPeriodId, contractId, "KY-2026-03", "Kỳ 03/2026",
            new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), true);

        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svcId, uomId, "BX_CONT_20", "Container", new DateOnly(2026, 3, 12), 6m),
            new(Guid.NewGuid(), contractId, svcId, uomId, "BX_CONT_20", "Container", new DateOnly(2026, 4, 5), 100m)
        };
        var pricing = new MutablePricingLookup
        {
            Prices =
            [
                new EffectivePriceItemDto(plId, "BG-01", 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
                    svcId, uomId, "BX_CONT_20", "Bốc xếp container 20ft", "Container", 500_000m, 0.10m)
            ]
        };

        var service = new PaymentStatementService(
            db,
            new StubContractLookup(contract),
            new StubPeriodLookup(closedMarch),
            productionRecordLookup: new StubProductionLookup(records),
            pricingBillingLookup: pricing);

        var created = await service.CreateAsync(
            new CreatePaymentStatementRequest(contractId, closedPeriodId),
            "kt1",
            CancellationToken.None,
            accountantId);

        // Chỉ tính 6 cont của tháng 3 = 3,000,000 (+ VAT 300,000 = 3,300,000); KHÔNG tính 100 cont tháng 4!
        Assert.Single(created.Lines);
        Assert.Equal(6m, created.Lines[0].Quantity);
        Assert.Equal(3_000_000m, created.TotalAmount);
        Assert.Equal(300_000m, created.VatAmount);
        Assert.Equal(3_300_000m, created.GrandTotal);
    }

    [Fact]
    public async Task CreateAsync_DuplicateActiveStatementForSamePeriod_ShouldReturnConflictWithExistingCode()
    {
        await using var db = CreatePaymentsDb();
        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var accountantId = Guid.NewGuid();
        var plId = Guid.NewGuid();
        var svcId = Guid.NewGuid();
        var uomId = Guid.NewGuid();

        var contract = new ContractLookupDto(
            contractId, "HD-DUP", Guid.NewGuid(), "HĐ hiệu lực",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Active", true, Guid.NewGuid(), accountantId);
        var closedPeriod = new BillingPeriodLookupDto(
            periodId, contractId, "KY-2026-03", "Kỳ 03/2026",
            new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), true);

        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svcId, uomId, "BX_CONT_20", "Container", new DateOnly(2026, 3, 10), 2m)
        };
        var pricing = new MutablePricingLookup
        {
            Prices =
            [
                new EffectivePriceItemDto(plId, "BG-01", 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
                    svcId, uomId, "BX_CONT_20", "Bốc xếp 20ft", "Container", 800_000m, 0.10m)
            ]
        };

        var service = new PaymentStatementService(
            db,
            new StubContractLookup(contract),
            new StubPeriodLookup(closedPeriod),
            productionRecordLookup: new StubProductionLookup(records),
            pricingBillingLookup: pricing);

        var first = await service.CreateAsync(
            new CreatePaymentStatementRequest(contractId, periodId),
            "kt1",
            CancellationToken.None,
            accountantId);

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateAsync(new CreatePaymentStatementRequest(contractId, periodId), "kt1", CancellationToken.None, accountantId));

        Assert.Contains(first.StatementNumber, ex.Message, StringComparison.Ordinal);
        Assert.Contains("Calculated", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateAsync_NonOwnerAccountantOrUnassignedContract_ShouldBeBlocked()
    {
        await using var db = CreatePaymentsDb();
        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var ownerAccountantId = Guid.NewGuid();
        var otherAccountantId = Guid.NewGuid();

        var assignedContract = new ContractLookupDto(
            contractId, "HD-OWN", Guid.NewGuid(), "HĐ đã gán kế toán",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Active", true, Guid.NewGuid(), ownerAccountantId);
        var closedPeriod = new BillingPeriodLookupDto(
            periodId, contractId, "KY-2026-03", "Kỳ 03/2026",
            new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), true);

        var serviceAssigned = new PaymentStatementService(
            db,
            new StubContractLookup(assignedContract),
            new StubPeriodLookup(closedPeriod));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            serviceAssigned.CreateAsync(new CreatePaymentStatementRequest(contractId, periodId), "kt2", CancellationToken.None, otherAccountantId));

        var unassignedContract = assignedContract with { PaymentOwnerUserId = null };
        var serviceUnassigned = new PaymentStatementService(
            db,
            new StubContractLookup(unassignedContract),
            new StubPeriodLookup(closedPeriod));

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            serviceUnassigned.CreateAsync(new CreatePaymentStatementRequest(contractId, periodId), "kt1", CancellationToken.None, ownerAccountantId));
        Assert.Contains("CONTRACT_ACCOUNTANT_REQUIRED", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pay03_AfterPriceListChanges_ExistingPaymentStatementSnapshotRemainsUnchanged()
    {
        await using var db = CreatePaymentsDb();
        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var accountantId = Guid.NewGuid();
        var plV1 = Guid.NewGuid();
        var plV2 = Guid.NewGuid();
        var svcId = Guid.NewGuid();
        var uomId = Guid.NewGuid();

        var contract = new ContractLookupDto(
            contractId, "HD-PAY03", Guid.NewGuid(), "HĐ kiểm thử snapshot PAY-03",
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            "Active", true, Guid.NewGuid(), accountantId);
        var closedPeriod = new BillingPeriodLookupDto(
            periodId, contractId, "KY-2026-03", "Kỳ 03/2026",
            new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), true);

        var records = new List<ProductionBillingRecordDto>
        {
            new(Guid.NewGuid(), contractId, svcId, uomId, "BX_CONT_20", "Container", new DateOnly(2026, 3, 10), 10m)
        };
        var pricingLookup = new MutablePricingLookup
        {
            Prices =
            [
                new EffectivePriceItemDto(plV1, "BG-PAY03", 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
                    svcId, uomId, "BX_CONT_20", "Bốc xếp container 20ft", "Container", 700_000m, 0.10m)
            ]
        };
        var usageTracker = new RecordingPricingUsageTracker();

        var service = new PaymentStatementService(
            db,
            new StubContractLookup(contract),
            new StubPeriodLookup(closedPeriod),
            pricingUsageTracker: usageTracker,
            productionRecordLookup: new StubProductionLookup(records),
            pricingBillingLookup: pricingLookup);

        // Lập bảng thanh toán theo bảng giá v1 (đơn giá 700,000 x 10 = 7,000,000; VAT 700,000; Tổng 7,700,000)
        var created = await service.CreateAsync(
            new CreatePaymentStatementRequest(contractId, periodId),
            "kt1",
            CancellationToken.None,
            accountantId);

        Assert.Contains(plV1, usageTracker.UsedPriceListIds);
        Assert.Equal(7_000_000m, created.TotalAmount);
        Assert.Equal(7_700_000m, created.GrandTotal);

        // Đổi bảng giá sang v2 với đơn giá tăng mạnh (1,500,000)
        pricingLookup.Prices =
        [
            new EffectivePriceItemDto(plV2, "BG-PAY03", 2, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
                svcId, uomId, "BX_CONT_20", "Bốc xếp container 20ft", "Container", 1_500_000m, 0.10m)
        ];

        // Đọc lại bảng thanh toán cũ -> toàn bộ đơn giá và tổng tiền snapshot giữ nguyên (PAY-03)
        var reloaded = await service.GetByIdAsync(created.Id);
        Assert.Single(reloaded.Lines);
        Assert.Equal(700_000m, reloaded.Lines[0].UnitPrice);
        Assert.Equal(10m, reloaded.Lines[0].Quantity);
        Assert.Equal(7_000_000m, reloaded.Lines[0].Amount);
        Assert.Equal(7_000_000m, reloaded.TotalAmount);
        Assert.Equal(700_000m, reloaded.VatAmount);
        Assert.Equal(7_700_000m, reloaded.GrandTotal);
    }
}
