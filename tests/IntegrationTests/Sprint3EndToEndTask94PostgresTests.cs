using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Audit.Persistence;
using Qtkd.Modules.Contracts.Accountants;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Payments.Reconciliation;
using Qtkd.Modules.Payments.Services;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Services;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Production.Services;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Testcontainers.PostgreSql;

namespace Qtkd.IntegrationTests;

/// <summary>
/// Fixture Testcontainers PostgreSQL 16 thật cho TASK-94:
/// chạy toàn bộ migration (QtkdDbContext, ProductionDbContext, PaymentsDbContext) và seed dữ liệu mẫu qua WebApplicationFactory.
/// </summary>
public sealed class Sprint3EndToEndTask94Fixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    public async Task InitializeAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("qtkd_task94_e2e")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        await _container.StartAsync();
        var connectionString = _container.GetConnectionString();

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.UseSetting("Database:SeedOnStartup", "true");
            builder.UseSetting("DailyStatusTransition:Enabled", "false");
            builder.ConfigureTestServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddSingleton<TimeProvider>(
                    new FixedClock(new DateTimeOffset(2026, 3, 25, 10, 0, 0, TimeSpan.FromHours(7))));
            });
        });

        // Kích hoạt khởi chạy host -> chạy Migration cả 3 DbContext & Seed dữ liệu mẫu
        using var _ = Factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

[Trait("Task", "94")]
[Trait("Database", "PostgreSQL")]
[Trait("Category", "Testcontainers")]
public sealed class Sprint3EndToEndTask94PostgresTests(Sprint3EndToEndTask94Fixture fixture)
    : IClassFixture<Sprint3EndToEndTask94Fixture>
{
    private async Task<(Contract Contract, ServiceCatalogItem Service, string CategoryCode, string UnitCode)> SeedActiveContractAndCatalogAsync(
        string prefix,
        Guid? paymentOwnerUserId = null)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
        var pricingDb = scope.ServiceProvider.GetRequiredService<PricingDbContext>();

        var service = await pricingDb.ServiceCatalogItems
            .AsNoTracking()
            .Include(s => s.ServiceCategory)
            .Include(s => s.UnitOfMeasure)
            .OrderByDescending(s => s.IsRequiredForBilling)
            .ThenBy(s => s.Code)
            .FirstAsync(s => s.IsActive);

        var contract = new Contract
        {
            Id = Guid.CreateVersion7(),
            Code = $"{prefix}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
            Title = $"Hợp đồng kiểm thử toàn chuỗi TASK-94 ({prefix})",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
            OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            PaymentOwnerUserId = paymentOwnerUserId,
            Status = ContractStatus.Active,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 500_000_000m
        };

        contractsDb.Contracts.Add(contract);
        await contractsDb.SaveChangesAsync();

        var categoryCode = service.ServiceCategory?.Code ?? "PORT_HANDLING";
        var unitCode = service.UnitOfMeasure?.Code ?? service.DefaultUnit;
        return (contract, service, categoryCode, unitCode);
    }

    [Fact]
    public async Task FullSprint3EndToEndChain_PriceListToProductionToClosePeriodToAssignAccountantToPaymentReconcileAndSubmit()
    {
        // Chuẩn bị hợp đồng đang hiệu lực (chưa gán Kế toán phụ trách lúc đầu)
        var (contract, serviceItem, categoryCode, unitCode) = await SeedActiveContractAndCatalogAsync("T94-E2E");

        // 1. Tạo bảng giá -> Gửi duyệt -> Duyệt -> Kích hoạt Effective trên PostgreSQL thật
        Guid priceListId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var pricingService = scope.ServiceProvider.GetRequiredService<IPricingService>();
            var pricingDb = scope.ServiceProvider.GetRequiredService<PricingDbContext>();
            var transition = new PriceListStatusTransitionHandler(
                pricingDb,
                NullLogger<PriceListStatusTransitionHandler>.Instance);

            var createdPl = await pricingService.CreateAsync(new CreatePriceListRequest(
                contract.Id,
                $"BG-T94-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                "Bảng giá toàn chuỗi TASK-94",
                categoryCode,
                new DateOnly(2026, 1, 1),
                new DateOnly(2026, 12, 31),
                [new PriceItemRequest(serviceItem.Code, unitCode, 1_234_567m)]));

            await pricingService.SubmitAsync(createdPl.Id, QtkdDataSeeder.Ids.UserNvKinhDoanh.ToString());
            await pricingService.ApproveAsync(createdPl.Id, QtkdDataSeeder.Ids.UserTpKinhDoanh.ToString());
            await transition.ExecuteAsync(new DateOnly(2026, 3, 1));

            var effectivePl = await pricingService.GetByIdAsync(createdPl.Id);
            Assert.Equal(PriceListStatus.Effective, effectivePl.Status);
            priceListId = createdPl.Id;
        }

        // 2. Phòng Khai thác nhập sản lượng:
        //    - Nhập thủ công qua ProductionService (TASK-78 + EfProductionPeriodStore thật)
        //    - Nhập hàng loạt từ CSV qua ProductionCsvImportService (TASK-79)
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var productionService = scope.ServiceProvider.GetRequiredService<ProductionService>();
            var manualRecord = await productionService.SaveAsync(
                QtkdDataSeeder.Ids.UserNvKhaiThac,
                null,
                new SaveProductionRecordRequest
                {
                    ContractId = contract.Id,
                    ServiceCatalogItemId = serviceItem.Id,
                    UnitOfMeasureId = serviceItem.UnitOfMeasureId,
                    OccurredOn = new DateOnly(2026, 3, 8),
                    Quantity = 0.5m,
                    Note = "Nhập thủ công TASK-78"
                });
            Assert.Equal(0.5m, manualRecord.Quantity);

            var csvImporter = scope.ServiceProvider.GetRequiredService<ProductionCsvImportService>();
            var csv = $"""
                ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
                {contract.Code},{serviceItem.Code},2026-03-10,0.5,{unitCode},Chuyến hàng kỳ tháng 3 (CSV)
                {contract.Code},{serviceItem.Code},2026-04-05,5,{unitCode},Chuyến hàng tháng 4 chưa chốt
                """;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            var importResult = await csvImporter.ImportAsync(QtkdDataSeeder.Ids.UserNvKhaiThac, stream);
            Assert.Equal(2, importResult.ImportedCount);
        }

        // 3. Khai thác tạo kỳ tháng 03/2026 và chốt kỳ (Closed) trên PostgreSQL thật
        Guid periodId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var periodService = scope.ServiceProvider.GetRequiredService<IProductionPeriodService>();
            var createdPeriod = await periodService.CreateAsync(new CreateBillingPeriodRequest(
                contract.Id,
                $"KY94-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                "Kỳ đối soát tháng 03/2026",
                new DateOnly(2026, 3, 1),
                new DateOnly(2026, 3, 31)),
                "Vũ Khai Thác");

            var closedPeriod = await periodService.CloseAsync(
                createdPeriod.Id,
                QtkdDataSeeder.Ids.UserNvKhaiThac,
                "Vũ Khai Thác");

            Assert.Equal(BillingPeriodStatus.Closed, closedPeriod.Status);
            Assert.True(closedPeriod.IsLocked);
            periodId = closedPeriod.Id;

            // Xác nhận sau khi chốt kỳ, nhập thủ công TASK-78 vào ngày trong kỳ bị chặn ngay bởi EfProductionPeriodStore
            var productionService = scope.ServiceProvider.GetRequiredService<ProductionService>();
            var blockedEx = await Assert.ThrowsAsync<ConflictException>(() => productionService.SaveAsync(
                QtkdDataSeeder.Ids.UserNvKhaiThac,
                null,
                new SaveProductionRecordRequest
                {
                    ContractId = contract.Id,
                    ServiceCatalogItemId = serviceItem.Id,
                    UnitOfMeasureId = serviceItem.UnitOfMeasureId,
                    OccurredOn = new DateOnly(2026, 3, 15),
                    Quantity = 2m,
                    Note = "Cố nhập vào kỳ đã chốt"
                }));
            Assert.Contains("PRODUCTION_PERIOD_CLOSED", blockedEx.Message, StringComparison.Ordinal);
        }

        // 4. Quản lý Kế toán gán Kế toán phụ trách (UserNvKetoan1) qua ContractAccountantService + EfContractAccountantStore thật (TASK-85)
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var accountantService = scope.ServiceProvider.GetRequiredService<ContractAccountantService>();
            var assigned = await accountantService.AssignAsync(
                QtkdDataSeeder.Ids.UserTpKetoan,
                contract.Id,
                new AssignContractAccountantRequest { PaymentOwnerUserId = QtkdDataSeeder.Ids.UserNvKetoan1 },
                correlationId: "task94-e2e");

            Assert.Equal(QtkdDataSeeder.Ids.UserNvKetoan1, assigned.PaymentOwnerUserId);

            // Xác nhận audit log AssignAccountant được ghi vào audit.audit_logs trong cùng transaction
            var auditDb = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
            var hasAudit = await auditDb.AuditLogs.AnyAsync(a =>
                a.EntityType == nameof(Contract)
                && a.EntityId == contract.Id.ToString()
                && a.Action == "AssignAccountant");
            Assert.True(hasAudit);
        }

        // 5. Kế toán phụ trách lập bảng thanh toán cho kỳ đã chốt tháng 03/2026
        Guid statementId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentStatementService>();
            var statement = await paymentService.CreateAsync(
                new CreatePaymentStatementRequest(contract.Id, periodId),
                "nv_ketoan_1",
                CancellationToken.None,
                QtkdDataSeeder.Ids.UserNvKetoan1);

            Assert.Equal(PaymentStatementStatus.Calculated, statement.Status);
            // Chỉ tính 1 đơn vị của tháng 3 (không tính 5 đơn vị tháng 4 chưa chốt):
            // 1,234,567 -> làm tròn 10đ = 1,234,570; VAT 10% = 123,460; Tổng = 1,358,030
            Assert.Single(statement.Lines);
            Assert.Equal(1m, statement.Lines[0].Quantity);
            Assert.Equal(1_234_570m, statement.TotalAmount);
            Assert.Equal(123_460m, statement.VatAmount);
            Assert.Equal(1_358_030m, statement.GrandTotal);
            statementId = statement.Id;

            // Xác nhận bảng giá đã được đánh dấu IsUsed = true (PRC-05)
            var pricingDb = scope.ServiceProvider.GetRequiredService<PricingDbContext>();
            var usedPl = await pricingDb.PriceLists.AsNoTracking().SingleAsync(p => p.Id == priceListId);
            Assert.True(usedPl.IsUsed);
        }

        // 6. Phòng Khai thác đối soát với khách hàng qua PaymentReconciliationService + EfPaymentWorkflowStore thật (TASK-91)
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var reconciliationService = scope.ServiceProvider.GetRequiredService<PaymentReconciliationService>();
            var proof = await reconciliationService.ReconcileAsync(
                QtkdDataSeeder.Ids.UserNvKhaiThac,
                statementId,
                "Khách hàng Công ty Biển Đông đã xác nhận sản lượng kỳ 03/2026 qua email ngày 25/03/2026.");

            Assert.Equal(QtkdDataSeeder.Ids.UserNvKhaiThac, proof.ReconciledBy);
            Assert.Contains("Biển Đông", proof.CustomerConfirmationNote);

            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentStatementService>();
            var reconciled = await paymentService.GetByIdAsync(statementId);
            Assert.Equal(PaymentStatementStatus.Reconciled, reconciled.Status);
            Assert.Equal(QtkdDataSeeder.Ids.UserNvKhaiThac, reconciled.ReconciledByUserId);
            Assert.NotNull(reconciled.ReconciledAt);
        }

        // 7. Kế toán gửi duyệt bảng thanh toán qua PaymentReconciliationService + Workflow dùng chung (Quản lý Kế toán -> Ban Giám đốc)
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var reconciliationService = scope.ServiceProvider.GetRequiredService<PaymentReconciliationService>();
            var workflowDb = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            var paymentsDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();

            var submission = await reconciliationService.SubmitAsync(
                QtkdDataSeeder.Ids.UserTpKetoan,
                statementId,
                key: $"t94-submit-{Guid.NewGuid():N}",
                comment: "Kính trình duyệt bảng thanh toán kỳ 03/2026");

            // Kiểm tra WorkflowInstance & WorkflowStepInstances trong PostgreSQL thật
            var instance = await workflowDb.WorkflowInstances
                .AsNoTracking()
                .Include(w => w.Steps)
                .SingleAsync(w => w.Id == submission.WorkflowInstanceId);

            Assert.Equal(WorkflowEntityType.PaymentStatement, instance.EntityType);
            Assert.Equal(statementId, instance.EntityId);
            Assert.Equal(WorkflowInstanceStatus.Running, instance.Status);

            var step1 = instance.Steps.Single(s => s.StepOrder == 1);
            Assert.Equal(WorkflowStepStatus.Pending, step1.Status);
            Assert.Equal(QtkdDataSeeder.Ids.UserTpKetoan, step1.AssigneeUserId);

            var persistedStatement = await paymentsDb.Statements.AsNoTracking().SingleAsync(s => s.Id == statementId);
            Assert.Equal(PaymentStatementStatus.Submitted, persistedStatement.Status);
        }
    }

    [Fact]
    public async Task ErrorCases_UnclosedPeriod_IneffectivePriceList_NonOwnerAccountant_AndSubmitBeforeReconcile()
    {
        var (contract, serviceItem, categoryCode, unitCode) = await SeedActiveContractAndCatalogAsync(
            "T94-ERR",
            paymentOwnerUserId: QtkdDataSeeder.Ids.UserNvKetoan1);

        // 1. Tạo bảng giá Draft (CHƯA duyệt / CHƯA hiệu lực)
        Guid draftPriceListId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var pricingService = scope.ServiceProvider.GetRequiredService<IPricingService>();
            var draftPl = await pricingService.CreateAsync(new CreatePriceListRequest(
                contract.Id,
                $"BG-ERR-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                "Bảng giá nháp chưa hiệu lực",
                categoryCode,
                new DateOnly(2026, 1, 1),
                new DateOnly(2026, 12, 31),
                [new PriceItemRequest(serviceItem.Code, unitCode, 850_000m)]));
            Assert.Equal(PriceListStatus.Draft, draftPl.Status);
            draftPriceListId = draftPl.Id;
        }

        // Nhập sản lượng vào kỳ tháng 3
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var csvImporter = scope.ServiceProvider.GetRequiredService<ProductionCsvImportService>();
            var csv = $"""
                ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
                {contract.Code},{serviceItem.Code},2026-03-12,3,{unitCode},Sản lượng test lỗi
                """;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            await csvImporter.ImportAsync(QtkdDataSeeder.Ids.UserNvKhaiThac, stream);
        }

        // Tạo kỳ tháng 3 (đang Open - CHƯA chốt)
        Guid periodId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var periodService = scope.ServiceProvider.GetRequiredService<IProductionPeriodService>();
            var openPeriod = await periodService.CreateAsync(new CreateBillingPeriodRequest(
                contract.Id,
                $"KYERR-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                "Kỳ tháng 03 chưa chốt",
                new DateOnly(2026, 3, 1),
                new DateOnly(2026, 3, 31)),
                "Vũ Khai Thác");
            periodId = openPeriod.Id;
        }

        // Ca lỗi 1: Sản lượng chưa chốt kỳ -> báo lỗi PAY-02
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentStatementService>();
            var ex = await Assert.ThrowsAsync<ConflictException>(() => paymentService.CreateAsync(
                new CreatePaymentStatementRequest(contract.Id, periodId),
                "nv_ketoan_1",
                CancellationToken.None,
                QtkdDataSeeder.Ids.UserNvKetoan1));
            Assert.Contains("PAY-02", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        // Chốt kỳ để test tiếp ca lỗi 2 (bảng giá chưa hiệu lực) và ca lỗi 3 (sai Kế toán phụ trách)
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var periodService = scope.ServiceProvider.GetRequiredService<IProductionPeriodService>();
            await periodService.CloseAsync(periodId, QtkdDataSeeder.Ids.UserNvKhaiThac, "Vũ Khai Thác");
        }

        // Ca lỗi 2: Bảng giá chưa hiệu lực (vẫn ở Draft) -> báo lỗi PAY-01
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentStatementService>();
            var ex = await Assert.ThrowsAsync<ConflictException>(() => paymentService.CreateAsync(
                new CreatePaymentStatementRequest(contract.Id, periodId),
                "nv_ketoan_1",
                CancellationToken.None,
                QtkdDataSeeder.Ids.UserNvKetoan1));
            Assert.Contains("PAY-01", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        // Ca lỗi 3: Người không phụ trách tạo bảng (UserNvKetoan2 gọi khi hợp đồng gán UserNvKetoan1) -> 403 Forbidden
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentStatementService>();
            await Assert.ThrowsAsync<ForbiddenException>(() => paymentService.CreateAsync(
                new CreatePaymentStatementRequest(contract.Id, periodId),
                "nv_ketoan_2",
                CancellationToken.None,
                QtkdDataSeeder.Ids.UserNvKetoan2));
        }

        // Kích hoạt bảng giá để tạo bảng thanh toán ở trạng thái Calculated -> test ca lỗi 4 (gửi duyệt khi chưa đối soát)
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var pricingService = scope.ServiceProvider.GetRequiredService<IPricingService>();
            var pricingDb = scope.ServiceProvider.GetRequiredService<PricingDbContext>();
            var transition = new PriceListStatusTransitionHandler(
                pricingDb,
                NullLogger<PriceListStatusTransitionHandler>.Instance);

            await pricingService.ApproveAsync(draftPriceListId, QtkdDataSeeder.Ids.UserTpKinhDoanh.ToString());
            await transition.ExecuteAsync(new DateOnly(2026, 3, 1));
        }

        // Ca lỗi 4: Tạo bảng thành công (Calculated) nhưng gửi duyệt khi CHƯA đối soát -> ConflictException
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var paymentService = scope.ServiceProvider.GetRequiredService<IPaymentStatementService>();
            var statement = await paymentService.CreateAsync(
                new CreatePaymentStatementRequest(contract.Id, periodId),
                "nv_ketoan_1",
                CancellationToken.None,
                QtkdDataSeeder.Ids.UserNvKetoan1);

            Assert.Equal(PaymentStatementStatus.Calculated, statement.Status);

            var submitEx = await Assert.ThrowsAsync<ConflictException>(() => paymentService.SubmitAsync(
                statement.Id,
                QtkdDataSeeder.Ids.UserNvKetoan1,
                idempotencyKey: $"t94-err-submit-{Guid.NewGuid():N}",
                comment: "Cố gửi duyệt khi chưa đối soát"));

            Assert.Contains("đối soát", submitEx.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
