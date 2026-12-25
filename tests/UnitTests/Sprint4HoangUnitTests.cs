using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Events;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Contracts.Services;
using Qtkd.Modules.Contracts.Validators;
using Qtkd.Modules.Customers.Persistence;
using Qtkd.Modules.Customers.Services;
using Qtkd.Modules.Customers.Validators;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Payments.Reconciliation;
using Qtkd.Modules.Payments.Services;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Services;

namespace Qtkd.UnitTests;

public class Sprint4HoangUnitTests
{
    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private sealed class RecordingEventPublisher : IDomainEventPublisher
    {
        public List<object> Events { get; } = [];

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken ct = default) where TEvent : IDomainEvent
        {
            Events.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWorkflowSubmissionClient : IWorkflowSubmissionClient
    {
        public List<WorkflowSubmissionRequest> Requests { get; } = [];

        public Task<WorkflowSubmissionResult> SubmitAsync(WorkflowSubmissionRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new WorkflowSubmissionResult(
                Guid.NewGuid(),
                1,
                Guid.NewGuid(),
                "Running",
                false));
        }

        public Task<WorkflowSubmissionResult?> FindByIdempotencyKeyAsync(
            Guid userId,
            string idempotencyKey,
            string? entityType = null,
            Guid? entityId = null,
            CancellationToken ct = default)
            => Task.FromResult<WorkflowSubmissionResult?>(null);
    }

    private sealed class StubContractLookup : IContractLookupService
    {
        private readonly ContractLookupDto _dto;
        public StubContractLookup(ContractLookupDto dto) => _dto = dto;

        public Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default)
            => Task.FromResult<ContractLookupDto?>(contractId == _dto.Id ? _dto : null);
    }

    private sealed class StubPeriodLookup : IBillingPeriodLookupService
    {
        private readonly BillingPeriodLookupDto _dto;
        public StubPeriodLookup(BillingPeriodLookupDto dto) => _dto = dto;

        public Task<BillingPeriodLookupDto?> GetByIdAsync(Guid periodId, CancellationToken ct = default)
            => Task.FromResult<BillingPeriodLookupDto?>(periodId == _dto.Id ? _dto : null);
    }

    private static ContractsDbContext CreateContractsDb() =>
        new(new DbContextOptionsBuilder<ContractsDbContext>()
            .UseInMemoryDatabase($"Sprint4Contracts_{Guid.NewGuid()}")
            .Options);

    private static PricingDbContext CreatePricingDb() =>
        new(new DbContextOptionsBuilder<PricingDbContext>()
            .UseInMemoryDatabase($"Sprint4Pricing_{Guid.NewGuid()}")
            .Options);

    private static PaymentsDbContext CreatePaymentsDb() =>
        new(new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseInMemoryDatabase($"Sprint4Payments_{Guid.NewGuid()}")
            .Options);

    [Fact]
    public async Task Task105_DailyTransitionHandler_WithFakeTimeProvider_ShouldActivateAndExpireContracts()
    {
        await using var db = CreateContractsDb();
        var events = new RecordingEventPublisher();
        var customerId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();

        var toActivate = new Contract
        {
            Id = Guid.NewGuid(),
            Code = "HD-2026-ACT",
            CustomerId = customerId,
            Title = "Chờ kích hoạt",
            EffectiveFrom = new DateOnly(2026, 6, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 500_000_000m,
            Currency = "VND",
            Status = ContractStatus.Approved,
            OwnerUserId = ownerId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var notYetDue = new Contract
        {
            Id = Guid.NewGuid(),
            Code = "HD-2026-FUT",
            CustomerId = customerId,
            Title = "Chưa tới ngày hiệu lực",
            EffectiveFrom = new DateOnly(2026, 7, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 200_000_000m,
            Currency = "VND",
            Status = ContractStatus.Approved,
            OwnerUserId = ownerId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var toExpire = new Contract
        {
            Id = Guid.NewGuid(),
            Code = "HD-2026-EXP",
            CustomerId = customerId,
            Title = "Đã hết hạn",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 5, 31),
            ContractValue = 300_000_000m,
            Currency = "VND",
            Status = ContractStatus.Active,
            OwnerUserId = ownerId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.Contracts.AddRange(toActivate, notYetDue, toExpire);
        await db.SaveChangesAsync();

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.FromHours(7)));
        var addendumApp = new AddendumApplicationService(db, events);
        var handler = new ContractStatusTransitionHandler(db, addendumApp, events);

        var businessDate = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);
        var updatedCount = await handler.ExecuteAsync(businessDate);

        Assert.Equal(2, updatedCount);
        Assert.Equal(ContractStatus.Active, (await db.Contracts.FindAsync(toActivate.Id))!.Status);
        Assert.Equal(ContractStatus.Approved, (await db.Contracts.FindAsync(notYetDue.Id))!.Status);
        Assert.Equal(ContractStatus.Expired, (await db.Contracts.FindAsync(toExpire.Id))!.Status);
        Assert.Equal(2, events.Events.OfType<ContractStatusChangedEvent>().Count());
    }

    private static CustomersDbContext CreateCustomersDb() =>
        new(new DbContextOptionsBuilder<CustomersDbContext>()
            .UseInMemoryDatabase($"Sprint4Customers_{Guid.NewGuid()}")
            .Options);

    [Fact]
    public async Task Task105_ExtendAndCancel_WithFakeTimeProvider_ShouldEnforceReasonAndStatusGuards()
    {
        await using var db = CreateContractsDb();
        await using var customersDb = CreateCustomersDb();
        var customerService = new CustomerService(
            customersDb,
            new CreateCustomerValidator(),
            new UpdateCustomerValidator(),
            new UpdateCustomerStatusValidator(),
            new GetCustomersQueryValidator());
        var events = new RecordingEventPublisher();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.FromHours(7)));
        var service = new ContractService(
            db,
            customerService,
            new ContractCodeGenerator(db),
            new CreateContractValidator(),
            eventPublisher: events,
            timeProvider: clock);

        var expiredContract = new Contract
        {
            Id = Guid.NewGuid(),
            Code = "HD-2026-EXT",
            CustomerId = Guid.NewGuid(),
            Title = "Hợp đồng hết hạn cần gia hạn",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 5, 31),
            ContractValue = 100_000_000m,
            Currency = "VND",
            Status = ContractStatus.Expired,
            OwnerUserId = Guid.NewGuid(),
            CreatedAt = clock.GetUtcNow()
        };
        db.Contracts.Add(expiredContract);
        await db.SaveChangesAsync();

        // Lý do trống -> 400 Validation
        await Assert.ThrowsAsync<ValidationAppException>(() =>
            service.ExtendAsync(expiredContract.Id, new ExtendContractRequest
            {
                NewEffectiveTo = new DateOnly(2026, 12, 31),
                Reason = "   "
            }));

        // Ngày mới <= ngày kết thúc cũ -> 400 Validation
        await Assert.ThrowsAsync<ValidationAppException>(() =>
            service.ExtendAsync(expiredContract.Id, new ExtendContractRequest
            {
                NewEffectiveTo = new DateOnly(2026, 5, 31),
                Reason = "Gia hạn không hợp lệ"
            }));

        // Gia hạn hợp lệ -> Expired chuyển Active trở lại, ghi lý do + thời điểm từ FakeTimeProvider
        var extended = await service.ExtendAsync(
            expiredContract.Id,
            new ExtendContractRequest
            {
                NewEffectiveTo = new DateOnly(2026, 12, 31),
                Reason = "Ký thỏa thuận gia hạn đợt 1"
            },
            Guid.NewGuid());

        Assert.Equal(ContractStatus.Active, extended.Status);
        Assert.Equal(new DateOnly(2026, 12, 31), extended.EffectiveTo);
        Assert.Equal("Ký thỏa thuận gia hạn đợt 1", extended.ExtendedReason);
        Assert.Equal(clock.GetUtcNow(), extended.ExtendedAt);

        // Hủy với lý do trống -> 400 Validation
        await Assert.ThrowsAsync<ValidationAppException>(() =>
            service.CancelAsync(expiredContract.Id, new CancelContractRequest { Reason = "" }));

        // Hủy hợp đồng thành công -> Cancelled và chặn sửa/gia hạn lại
        var cancelled = await service.CancelAsync(
            expiredContract.Id,
            new CancelContractRequest { Reason = "Khách hàng thanh lý trước hạn" },
            Guid.NewGuid());

        Assert.Equal(ContractStatus.Cancelled, cancelled.Status);
        Assert.Equal("Khách hàng thanh lý trước hạn", cancelled.CancelledReason);
        Assert.Equal(clock.GetUtcNow(), cancelled.CancelledAt);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.ExtendAsync(expiredContract.Id, new ExtendContractRequest
            {
                NewEffectiveTo = new DateOnly(2027, 6, 30),
                Reason = "Thử gia hạn sau khi hủy"
            }));

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.UpdateAsync(expiredContract.Id, new UpdateContractRequest
            {
                Title = "Thử sửa sau hủy",
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 12, 31),
                ContractValue = 100_000_000m,
                Currency = "VND"
            }));
    }

    [Fact]
    public async Task Task107_SequentialAddenda_WorkflowApprovalAndEffectiveDate_ShouldApplyTermsAndSplitPriceList()
    {
        await using var contractsDb = CreateContractsDb();
        await using var pricingDb = CreatePricingDb();
        var events = new RecordingEventPublisher();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 8, 0, 0, TimeSpan.FromHours(7)));

        var contractId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();

        var contract = new Contract
        {
            Id = contractId,
            Code = "HD-2026-PLSEQ",
            CustomerId = customerId,
            Title = "Hợp đồng kiểm thử phụ lục nối tiếp",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 1_500_000_000m,
            Currency = "VND",
            PaymentTerms = "Thanh toán trong 30 ngày",
            ServiceTerms = "Bốc xếp tiêu chuẩn",
            Status = ContractStatus.Active,
            OwnerUserId = ownerId,
            CreatedAt = clock.GetUtcNow()
        };
        contractsDb.Contracts.Add(contract);
        await contractsDb.SaveChangesAsync();

        var cat = new ServiceCategory { Id = Guid.NewGuid(), Code = "PORT_HANDLING", Name = "Bốc xếp", IsActive = true };
        var uom = new UnitOfMeasure { Id = Guid.NewGuid(), Code = "CONTAINER", Name = "Container", IsActive = true };
        var catalog = new ServiceCatalogItem
        {
            Id = Guid.NewGuid(),
            Code = "CONT",
            Name = "Nâng hạ container",
            ServiceCategoryId = cat.Id,
            DefaultUnit = "Container",
            VatRate = 0.10m,
            IsActive = true
        };
        pricingDb.ServiceCategories.Add(cat);
        pricingDb.UnitsOfMeasure.Add(uom);
        pricingDb.ServiceCatalogItems.Add(catalog);

        var initialPriceList = new PriceList
        {
            Id = Guid.NewGuid(),
            Code = "BG-HD-PLSEQ",
            Name = "Bảng giá ban đầu",
            Scope = PriceListScope.Contract,
            ContractId = contractId,
            CustomerId = customerId,
            ServiceCategoryId = cat.Id,
            ServiceCategory = cat.Code,
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Version = 1,
            Status = PriceListStatus.Effective,
            Items =
            [
                new PriceItem
                {
                    Id = Guid.NewGuid(),
                    ServiceCatalogItemId = catalog.Id,
                    UnitOfMeasureId = uom.Id,
                    ServiceCode = "CONT",
                    ServiceName = "Nâng hạ container",
                    Unit = "Container",
                    UnitPrice = 500_000m,
                    VatRate = 0.10m
                }
            ]
        };
        pricingDb.PriceLists.Add(initialPriceList);
        await pricingDb.SaveChangesAsync();

        var pricingService = new PricingService(
            pricingDb,
            new StubContractLookup(new ContractLookupDto(contractId, contract.Code, customerId, contract.Title, contract.EffectiveFrom, contract.EffectiveTo, "Active", true, ownerId)));

        var addendumApp = new AddendumApplicationService(contractsDb, events, pricingService);
        var wfClient = new FakeWorkflowSubmissionClient();
        var addendumService = new AddendumService(
            contractsDb,
            workflowSubmissionClient: wfClient,
            eventPublisher: events,
            timeProvider: clock);
        var syncService = new ContractStatusSyncService(contractsDb, events, addendumApp, clock);
        var transitionHandler = new ContractStatusTransitionHandler(contractsDb, addendumApp, events);

        // Phụ lục 1: Gia hạn đến 2027-06-30 hiệu lực từ 2026-07-01 (duyệt trước ngày hiệu lực)
        var pl1 = await addendumService.CreateAsync(contractId, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.ExtendTerm,
            EffectiveFrom = new DateOnly(2026, 7, 1),
            NewEffectiveTo = new DateOnly(2027, 6, 30),
            Description = "Gia hạn thêm 6 tháng"
        }, ownerId);
        contractsDb.ContractAttachments.Add(new ContractAttachment
        {
            Id = Guid.NewGuid(),
            ContractId = contractId,
            AddendumId = pl1.Id,
            FileName = "pl1.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1024,
            StoragePath = "/tmp/pl1.pdf",
            IsMainDocument = true,
            CreatedAt = clock.GetUtcNow()
        });
        await contractsDb.SaveChangesAsync();
        await addendumService.SubmitAsync(contractId, pl1.Id, new SubmitContractRequest(), ownerId);
        await syncService.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Addendum", pl1.Id, "Approved", ownerId, null));

        // Chưa tới 2026-07-01 -> pl1 mới ở Approved, chưa IsApplied, EffectiveTo gốc vẫn giữ nguyên
        var pl1Entity = await contractsDb.ContractAddenda.FindAsync(pl1.Id);
        Assert.Equal(ContractStatus.Approved, pl1Entity!.Status);
        Assert.False(pl1Entity.IsApplied);
        Assert.Equal(new DateOnly(2026, 12, 31), (await contractsDb.Contracts.FindAsync(contractId))!.EffectiveTo);

        // Phụ lục 2: Đổi điều khoản thanh toán từ 2026-07-10
        var pl2 = await addendumService.CreateAsync(contractId, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PaymentTerms,
            EffectiveFrom = new DateOnly(2026, 7, 10),
            NewPaymentTerms = "Thanh toán trong 15 ngày",
            Description = "Rút ngắn kỳ công nợ"
        }, ownerId);
        contractsDb.ContractAttachments.Add(new ContractAttachment
        {
            Id = Guid.NewGuid(),
            ContractId = contractId,
            AddendumId = pl2.Id,
            FileName = "pl2.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1024,
            StoragePath = "/tmp/pl2.pdf",
            IsMainDocument = true,
            CreatedAt = clock.GetUtcNow()
        });
        await contractsDb.SaveChangesAsync();
        await addendumService.SubmitAsync(contractId, pl2.Id, new SubmitContractRequest(), ownerId);
        await syncService.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Addendum", pl2.Id, "Approved", ownerId, null));

        // Phụ lục 3: Đổi đơn giá CONT lên 620.000đ từ 2026-08-01
        var pl3 = await addendumService.CreateAsync(contractId, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            EffectiveFrom = new DateOnly(2026, 8, 1),
            Description = "Điều chỉnh đơn giá CONT theo phụ lục 03",
            PriceItems =
            [
                new CreateAddendumPriceItemRequest
                {
                    ServiceCode = "CONT",
                    ServiceName = "Nâng hạ container",
                    Unit = "Container",
                    NewUnitPrice = 620_000m
                }
            ]
        }, ownerId);
        contractsDb.ContractAttachments.Add(new ContractAttachment
        {
            Id = Guid.NewGuid(),
            ContractId = contractId,
            AddendumId = pl3.Id,
            FileName = "pl3.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1024,
            StoragePath = "/tmp/pl3.pdf",
            IsMainDocument = true,
            CreatedAt = clock.GetUtcNow()
        });
        await contractsDb.SaveChangesAsync();
        await addendumService.SubmitAsync(contractId, pl3.Id, new SubmitContractRequest(), ownerId);
        await syncService.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Addendum", pl3.Id, "Approved", ownerId, null));

        // Đến ngày 2026-07-01: Chỉ áp dụng PL1
        await transitionHandler.ExecuteAsync(new DateOnly(2026, 7, 1));
        var updatedContractMid = await contractsDb.Contracts.FindAsync(contractId);
        Assert.Equal(new DateOnly(2027, 6, 30), updatedContractMid!.EffectiveTo);
        Assert.Equal("Thanh toán trong 30 ngày", updatedContractMid.PaymentTerms);

        // Đến ngày 2026-08-01: PL2 + PL3 cùng áp dụng theo thứ tự thời gian
        clock.SetUtcNow(new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.FromHours(7)));
        await transitionHandler.ExecuteAsync(new DateOnly(2026, 8, 1));

        var finalContract = await contractsDb.Contracts.FindAsync(contractId);
        Assert.Equal(new DateOnly(2027, 6, 30), finalContract!.EffectiveTo);
        Assert.Equal("Thanh toán trong 15 ngày", finalContract.PaymentTerms);

        // Kiểm tra bảng giá đã tách kỳ chính xác: 01/01..31/07 giữ 500k, 01/08..30/06/2027 dùng 620k
        var priceLists = await pricingDb.PriceLists
            .Include(p => p.Items)
            .Where(p => p.ContractId == contractId)
            .OrderBy(p => p.Version)
            .ToListAsync();

        Assert.Equal(2, priceLists.Count);
        Assert.Equal(new DateOnly(2026, 7, 31), priceLists[0].ValidTo);
        Assert.Equal(500_000m, priceLists[0].Items.Single().UnitPrice);

        Assert.Equal(PriceListStatus.Effective, priceLists[1].Status);
        Assert.Equal(new DateOnly(2026, 8, 1), priceLists[1].ValidFrom);
        Assert.Equal(new DateOnly(2027, 6, 30), priceLists[1].ValidTo);
        Assert.Equal(620_000m, priceLists[1].Items.Single().UnitPrice);

        var terms = await addendumService.GetEffectiveTermsAsync(contractId);
        Assert.Equal(3, terms.AppliedAddendumCodes.Count);
        Assert.Equal("Thanh toán trong 15 ngày", terms.PaymentTerms);
    }

    [Fact]
    public async Task Task108_PaymentAdjustment_ShouldCreateSubmitAndApproveThroughWorkflow_WithoutAlteringOriginal()
    {
        await using var db = CreatePaymentsDb();
        var accountantId = Guid.NewGuid();
        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();

        var contractLookup = new StubContractLookup(new ContractLookupDto(
            contractId,
            "HD-2026-ADJ",
            Guid.NewGuid(),
            "HĐ điều chỉnh",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            "Active",
            true,
            Guid.NewGuid(),
            accountantId));
        var periodLookup = new StubPeriodLookup(new BillingPeriodLookupDto(
            periodId,
            contractId,
            "2026-07",
            "Kỳ 07/2026",
            new DateOnly(2026, 7, 1),
            new DateOnly(2026, 7, 31),
            true));

        var wfClient = new FakeWorkflowSubmissionClient();
        var paymentService = new PaymentStatementService(db, contractLookup, periodLookup, workflowClient: wfClient);

        // Tạo, đối soát, trình duyệt và duyệt bảng gốc
        var original = await paymentService.CreateAsync(
            new CreatePaymentStatementRequest(contractId, periodId),
            "Kế toán A",
            actorUserId: accountantId);

        // Không thể tạo điều chỉnh khi chưa Approved/Signed
        await Assert.ThrowsAsync<ConflictException>(() =>
            paymentService.CreateAdjustmentAsync(original.Id, new CreatePaymentAdjustmentRequest("Sửa sớm"), accountantId));

        await paymentService.ReconcileAsync(original.Id, "KH đồng ý", Guid.NewGuid(), "Khai thác");
        await paymentService.SubmitAsync(original.Id, accountantId, Guid.NewGuid().ToString(), "Trình duyệt bản gốc");
        await paymentService.SyncOutcomeAsync(original.Id, "Approved", Guid.NewGuid(), null);

        // Lý do điều chỉnh rỗng -> 400 Validation
        await Assert.ThrowsAsync<ValidationAppException>(() =>
            paymentService.CreateAdjustmentAsync(original.Id, new CreatePaymentAdjustmentRequest("   "), accountantId));

        // Chặn hủy trực tiếp bảng gốc đã Approved (PAY-05)
        await Assert.ThrowsAsync<ConflictException>(() =>
            paymentService.CancelAsync(original.Id, "Thử sửa/hủy bản gốc", accountantId, "Kế toán A"));

        // Tạo hồ sơ điều chỉnh (sửa sản lượng từ 10 -> 12)
        var adjustment = await paymentService.CreateAdjustmentAsync(
            original.Id,
            new CreatePaymentAdjustmentRequest(
                "Bổ sung 2 container phát sinh muộn",
                [new CreatePaymentLineRequest("CONT", "Nâng hạ / xử lý container", "container", 500_000m, 12m)]),
            accountantId,
            "Kế toán A");

        Assert.True(adjustment.IsAdjustment);
        Assert.Equal(original.Id, adjustment.OriginalStatementId);
        Assert.Equal(original.StatementNumber, adjustment.OriginalStatementNumber);
        Assert.Equal("Bổ sung 2 container phát sinh muộn", adjustment.AdjustmentReason);
        Assert.Equal(6_000_000m, adjustment.TotalAmount);
        Assert.Equal(6_600_000m, adjustment.GrandTotal);

        // Đi qua luồng duyệt dùng chung
        var submittedAdj = await paymentService.SubmitAsync(adjustment.Id, accountantId, Guid.NewGuid().ToString(), "Trình duyệt điều chỉnh");
        Assert.Equal(PaymentStatementStatus.Submitted, submittedAdj.Status);
        Assert.Single(wfClient.Requests, r => r.EntityId == adjustment.Id && r.EntityType == "PaymentStatement");

        await paymentService.SyncOutcomeAsync(adjustment.Id, "Approved", Guid.NewGuid(), null);

        var reloadedOriginal = await paymentService.GetByIdAsync(original.Id);
        var reloadedAdjustment = await paymentService.GetByIdAsync(adjustment.Id);

        Assert.Equal(PaymentStatementStatus.Approved, reloadedOriginal.Status);
        Assert.Equal(5_500_000m, reloadedOriginal.GrandTotal);
        Assert.Equal(PaymentStatementStatus.Approved, reloadedAdjustment.Status);
        Assert.Equal(6_600_000m, reloadedAdjustment.GrandTotal);
    }
}
