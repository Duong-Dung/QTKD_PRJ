using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Auditing;
using Qtkd.Modules.Audit.Controllers;
using Qtkd.Modules.Audit.Entities;
using Qtkd.Modules.Audit.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Customers.Entities;
using Qtkd.Modules.Customers.Persistence;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.UnitTests;

/// <summary>
/// TASK-112 (PB-32): Unit tests cho Audit Trail (snapshot, bất biến, lọc & phân trang).
/// </summary>
[Trait("Task", "112")]
public sealed class AuditTrailTask112UnitTests
{
    private static AuditDbContext CreateAuditDb() =>
        new(new DbContextOptionsBuilder<AuditDbContext>()
            .UseInMemoryDatabase($"AuditUnit_{Guid.NewGuid()}")
            .Options);

    private static ContractsDbContext CreateContractsDb() =>
        new(new DbContextOptionsBuilder<ContractsDbContext>()
            .UseInMemoryDatabase($"ContractsAuditUnit_{Guid.NewGuid()}")
            .Options);

    private static PricingDbContext CreatePricingDb() =>
        new(new DbContextOptionsBuilder<PricingDbContext>()
            .UseInMemoryDatabase($"PricingAuditUnit_{Guid.NewGuid()}")
            .Options);

    private static PaymentsDbContext CreatePaymentsDb() =>
        new(new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseInMemoryDatabase($"PaymentsAuditUnit_{Guid.NewGuid()}")
            .Options);

    private static CustomersDbContext CreateCustomersDb() =>
        new(new DbContextOptionsBuilder<CustomersDbContext>()
            .UseInMemoryDatabase($"CustomersAuditUnit_{Guid.NewGuid()}")
            .Options);

    private static HttpContextAccessor CreateHttpContextAccessor(string actorName, string correlationId)
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, actorName),
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())
        ], authenticationType: "TestAuth"));
        context.Request.Headers["X-Correlation-Id"] = correlationId;
        return new HttpContextAccessor { HttpContext = context };
    }

    [Fact]
    public async Task AuditDbContext_Insert_SucceedsAndStoresSnapshots()
    {
        await using var db = CreateAuditDb();
        var entityId = Guid.NewGuid().ToString();
        var log = new AuditLog
        {
            EntityType = "Contract",
            EntityId = entityId,
            Action = "Create",
            Actor = "nv_kinhdoanh",
            Timestamp = DateTimeOffset.UtcNow,
            BeforeJson = null,
            AfterJson = """{"Code":"HD-2026-0001","Status":"Draft"}""",
            CorrelationId = "corr-001"
        };

        db.AuditLogs.Add(log);
        var saved = await db.SaveChangesAsync();

        Assert.Equal(1, saved);
        var persisted = await db.AuditLogs.AsNoTracking().SingleAsync();
        Assert.Equal("Contract", persisted.EntityType);
        Assert.Equal(entityId, persisted.EntityId);
        Assert.Equal("Create", persisted.Action);
        Assert.Equal("nv_kinhdoanh", persisted.Actor);
        Assert.Null(persisted.BeforeJson);
        Assert.Contains("HD-2026-0001", persisted.AfterJson);
    }

    [Fact]
    public async Task AuditDbContext_UpdateExistingAuditLog_ThrowsAppendOnlyException()
    {
        await using var db = CreateAuditDb();
        var log = new AuditLog
        {
            EntityType = "Contract",
            EntityId = Guid.NewGuid().ToString(),
            Action = "Create",
            Actor = "nv_kinhdoanh",
            AfterJson = """{"Title":"Bản gốc"}"""
        };
        db.AuditLogs.Add(log);
        await db.SaveChangesAsync();

        log.AfterJson = """{"Title":"Bị sửa trái phép"}""";

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);

        var syncEx = Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        Assert.Contains("append-only", syncEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuditDbContext_DeleteExistingAuditLog_ThrowsAppendOnlyException()
    {
        await using var db = CreateAuditDb();
        var log = new AuditLog
        {
            EntityType = "PriceList",
            EntityId = Guid.NewGuid().ToString(),
            Action = "Approve",
            Actor = "tp_ketoan",
            BeforeJson = """{"Status":"Submitted"}""",
            AfterJson = """{"Status":"Approved"}"""
        };
        db.AuditLogs.Add(log);
        await db.SaveChangesAsync();

        db.AuditLogs.Remove(log);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Interceptor_CapturesContractLifecycle_WithExactActorActionAndSnapshots()
    {
        await using var db = CreateContractsDb();
        var interceptor = new AuditSaveChangesInterceptor(CreateHttpContextAccessor("nv_kinhdoanh", "corr-ctr-1"));

        var contract = new Contract
        {
            Code = "HD-T112-001",
            CustomerId = Guid.NewGuid(),
            Title = "Hợp đồng ban đầu",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 100_000_000m,
            Status = ContractStatus.Draft,
            OwnerUserId = Guid.NewGuid()
        };

        // 1. Create
        db.Contracts.Add(contract);
        var createEntries = interceptor.BuildPendingEntries(db);
        var createEntry = Assert.Single(createEntries);
        Assert.Equal("Contract", createEntry.EntityType);
        Assert.Equal(contract.Id.ToString(), createEntry.EntityId);
        Assert.Equal("Create", createEntry.Action);
        Assert.Equal("nv_kinhdoanh", createEntry.Actor);
        Assert.Equal("corr-ctr-1", createEntry.CorrelationId);
        Assert.Null(createEntry.BeforeJson);
        Assert.Equal("Hợp đồng ban đầu", JsonDocument.Parse(createEntry.AfterJson!).RootElement.GetProperty("Title").GetString());
        await db.SaveChangesAsync();

        // 2. Update metadata
        contract.Title = "Hợp đồng đã sửa lần 2";
        contract.ContractValue = 250_000_000m;
        var updateEntries = interceptor.BuildPendingEntries(db);
        var updateEntry = Assert.Single(updateEntries);
        Assert.Equal("Update", updateEntry.Action);
        Assert.Equal("Hợp đồng ban đầu", JsonDocument.Parse(updateEntry.BeforeJson!).RootElement.GetProperty("Title").GetString());
        Assert.Equal("Hợp đồng đã sửa lần 2", JsonDocument.Parse(updateEntry.AfterJson!).RootElement.GetProperty("Title").GetString());
        Assert.Equal(100_000_000m, JsonDocument.Parse(updateEntry.BeforeJson!).RootElement.GetProperty("ContractValue").GetDecimal());
        Assert.Equal(250_000_000m, JsonDocument.Parse(updateEntry.AfterJson!).RootElement.GetProperty("ContractValue").GetDecimal());
        await db.SaveChangesAsync();

        // 3. Approve transition
        var approveInterceptor = new AuditSaveChangesInterceptor(CreateHttpContextAccessor("tran_giamdoc", "corr-ctr-approve"));
        contract.Status = ContractStatus.Approved;
        var approveEntry = Assert.Single(approveInterceptor.BuildPendingEntries(db));
        Assert.Equal("Approve", approveEntry.Action);
        Assert.Equal("tran_giamdoc", approveEntry.Actor);
        Assert.Equal("Draft", JsonDocument.Parse(approveEntry.BeforeJson!).RootElement.GetProperty("Status").GetString());
        Assert.Equal("Approved", JsonDocument.Parse(approveEntry.AfterJson!).RootElement.GetProperty("Status").GetString());
        await db.SaveChangesAsync();

        // 4. Reject transition
        contract.Status = ContractStatus.Rejected;
        var rejectEntry = Assert.Single(approveInterceptor.BuildPendingEntries(db));
        Assert.Equal("Reject", rejectEntry.Action);
        Assert.Equal("Approved", JsonDocument.Parse(rejectEntry.BeforeJson!).RootElement.GetProperty("Status").GetString());
        Assert.Equal("Rejected", JsonDocument.Parse(rejectEntry.AfterJson!).RootElement.GetProperty("Status").GetString());
        await db.SaveChangesAsync();

        // 5. Generic status transition
        contract.Status = ContractStatus.UnderReview;
        var transitionEntry = Assert.Single(approveInterceptor.BuildPendingEntries(db));
        Assert.Equal("Transition", transitionEntry.Action);
        await db.SaveChangesAsync();

        // 6. Delete
        db.Contracts.Remove(contract);
        var deleteEntry = Assert.Single(interceptor.BuildPendingEntries(db));
        Assert.Equal("Delete", deleteEntry.Action);
        Assert.NotNull(deleteEntry.BeforeJson);
        Assert.Null(deleteEntry.AfterJson);

        // 7. Old snapshots remain immutable after subsequent changes
        Assert.Equal("Hợp đồng ban đầu", JsonDocument.Parse(createEntry.AfterJson!).RootElement.GetProperty("Title").GetString());
        Assert.Equal("Hợp đồng ban đầu", JsonDocument.Parse(updateEntry.BeforeJson!).RootElement.GetProperty("Title").GetString());
        Assert.Equal("Draft", JsonDocument.Parse(approveEntry.BeforeJson!).RootElement.GetProperty("Status").GetString());
    }

    [Fact]
    public async Task Interceptor_CapturesPriceListAndPaymentStatement_AndIgnoresUnchangedAndNonAuditedEntities()
    {
        var interceptor = new AuditSaveChangesInterceptor(CreateHttpContextAccessor("tp_ketoan", "corr-biz-1"));

        // PriceList + PriceItem
        await using (var pricingDb = CreatePricingDb())
        {
            var priceList = new PriceList
            {
                Code = "BG-T112-01",
                Name = "Bảng giá test TASK-112",
                ContractId = Guid.NewGuid(),
                ServiceCategory = "PORT_HANDLING",
                ValidFrom = new DateOnly(2026, 1, 1),
                ValidTo = new DateOnly(2026, 12, 31),
                Status = PriceListStatus.Draft
            };
            priceList.Items.Add(new PriceItem
            {
                ServiceCode = "BX_CONT_20",
                ServiceName = "Bốc xếp 20ft",
                Unit = "Container",
                UnitPrice = 850_000m
            });
            pricingDb.PriceLists.Add(priceList);

            var entries = interceptor.BuildPendingEntries(pricingDb);
            Assert.Equal(2, entries.Count);
            Assert.Contains(entries, e => e.EntityType == "PriceList" && e.Action == "Create" && e.Actor == "tp_ketoan");
            Assert.Contains(entries, e => e.EntityType == "PriceItem" && e.Action == "Create" && e.AfterJson!.Contains("850000"));
        }

        // PaymentStatement + PaymentLine
        await using (var paymentsDb = CreatePaymentsDb())
        {
            var statement = new PaymentStatement
            {
                StatementNumber = "BTT-T112-01",
                ContractId = Guid.NewGuid(),
                CustomerId = Guid.NewGuid(),
                PeriodId = Guid.NewGuid(),
                PeriodCode = "2026-12",
                PeriodName = "Kỳ tháng 12",
                TotalAmount = 8_500_000m,
                VatAmount = 850_000m,
                GrandTotal = 9_350_000m,
                Status = PaymentStatementStatus.Draft
            };
            statement.Lines.Add(new PaymentLine
            {
                ServiceCode = "BX_CONT_20",
                ServiceName = "Bốc xếp 20ft",
                Unit = "Container",
                UnitPrice = 850_000m,
                Quantity = 10m,
                Amount = 8_500_000m,
                VatRate = 0.10m,
                VatAmount = 850_000m,
                LineTotal = 9_350_000m
            });
            paymentsDb.Statements.Add(statement);

            var entries = interceptor.BuildPendingEntries(paymentsDb);
            Assert.Equal(2, entries.Count);
            Assert.Contains(entries, e => e.EntityType == "PaymentStatement" && e.Action == "Create" && e.AfterJson!.Contains("BTT-T112-01"));
            Assert.Contains(entries, e => e.EntityType == "PaymentLine" && e.Action == "Create" && e.AfterJson!.Contains("9350000"));
        }

        // RowVersion-only modification is ignored
        await using (var contractsDb = CreateContractsDb())
        {
            var contract = new Contract
            {
                Code = "HD-NOOP",
                CustomerId = Guid.NewGuid(),
                Title = "No-op contract",
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 12, 31),
                OwnerUserId = Guid.NewGuid()
            };
            contractsDb.Contracts.Add(contract);
            await contractsDb.SaveChangesAsync();

            contractsDb.Entry(contract).Property(c => c.RowVersion).IsModified = true;
            contractsDb.Entry(contract).Property(c => c.RowVersion).CurrentValue = 99u;
            Assert.Empty(interceptor.BuildPendingEntries(contractsDb));
        }

        // Non-audited entity (Customer) is ignored
        await using (var customersDb = CreateCustomersDb())
        {
            customersDb.Customers.Add(new Customer
            {
                Code = "KH-IGNORED",
                Name = "Khách hàng không nằm trong danh sách interceptor"
            });
            Assert.Empty(interceptor.BuildPendingEntries(customersDb));
        }
    }

    [Fact]
    public void Interceptor_WithoutHttpContext_FallsBackToSystemActor()
    {
        using var db = CreateContractsDb();
        var interceptor = new AuditSaveChangesInterceptor(httpContextAccessor: null);
        db.Contracts.Add(new Contract
        {
            Code = "HD-SYS",
            CustomerId = Guid.NewGuid(),
            Title = "System job contract",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            OwnerUserId = Guid.NewGuid()
        });

        var entry = Assert.Single(interceptor.BuildPendingEntries(db));
        Assert.Equal("system", entry.Actor);
        Assert.Null(entry.CorrelationId);
    }

    [Fact]
    public async Task AuditController_GetByEntityAndGetLogs_FilterCorrectly_IncludingUtcPlus7Dates()
    {
        await using var db = CreateAuditDb();
        var contractId = Guid.NewGuid().ToString();
        var otherId = Guid.NewGuid().ToString();

        // 2026-12-27 23:30 UTC == 2026-12-28 06:30 UTC+7
        var dec28MorningVn = new DateTimeOffset(2026, 12, 27, 23, 30, 0, TimeSpan.Zero);
        // 2026-12-27 10:00 UTC == 2026-12-27 17:00 UTC+7
        var dec27AfternoonVn = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

        db.AuditLogs.AddRange(
            new AuditLog
            {
                EntityType = "Contract",
                EntityId = contractId,
                Action = "Create",
                Actor = "nv_kinhdoanh",
                Timestamp = dec27AfternoonVn,
                AfterJson = """{"Title":"V1","Status":"Draft"}"""
            },
            new AuditLog
            {
                EntityType = "Contract",
                EntityId = contractId,
                Action = "Update",
                Actor = "tp_phapche",
                Timestamp = dec28MorningVn,
                BeforeJson = """{"Title":"V1","Status":"Draft"}""",
                AfterJson = """{"Title":"V2","Status":"Draft"}"""
            },
            new AuditLog
            {
                EntityType = "PriceList",
                EntityId = otherId,
                Action = "Approve",
                Actor = "tp_ketoan",
                Timestamp = dec28MorningVn,
                BeforeJson = """{"Status":"Submitted"}""",
                AfterJson = """{"Status":"Approved"}"""
            });
        await db.SaveChangesAsync();

        var controller = new AuditController(db);

        // Case-insensitive GetByEntity ordered newest first
        var byEntityResult = await controller.GetByEntity("contract", contractId);
        var byEntityItems = Assert.IsType<OkObjectResult>(byEntityResult.Result).Value as IReadOnlyList<AuditLogDto>;
        Assert.NotNull(byEntityItems);
        Assert.Equal(2, byEntityItems.Count);
        Assert.Equal("Update", byEntityItems[0].Action);
        Assert.Equal("Create", byEntityItems[1].Action);
        Assert.Contains("\"V1\"", byEntityItems[1].AfterJson);

        // Filter by UTC+7 date = 2026-12-28 should catch 2026-12-27 23:30 UTC but exclude 2026-12-27 10:00 UTC
        var dateResult = await controller.GetLogs(
            fromDate: new DateOnly(2026, 12, 28),
            toDate: new DateOnly(2026, 12, 28),
            pageIndex: 1,
            pageSize: 10);
        var datePage = Assert.IsType<Qtkd.BuildingBlocks.Common.PagedResult<AuditLogDto>>(
            Assert.IsType<OkObjectResult>(dateResult.Result).Value);
        Assert.Equal(2, datePage.TotalCount);
        Assert.DoesNotContain(datePage.Items, x => x.Action == "Create");

        // Filter by entityType + actor
        var filterResult = await controller.GetLogs(
            entityType: "Contract",
            actor: "phapche",
            pageIndex: 1,
            pageSize: 10);
        var filterPage = Assert.IsType<Qtkd.BuildingBlocks.Common.PagedResult<AuditLogDto>>(
            Assert.IsType<OkObjectResult>(filterResult.Result).Value);
        var single = Assert.Single(filterPage.Items);
        Assert.Equal("tp_phapche", single.Actor);
        Assert.Equal("Update", single.Action);
    }
}
