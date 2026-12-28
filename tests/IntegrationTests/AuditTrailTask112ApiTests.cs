using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.BuildingBlocks.Common;
using Qtkd.Modules.Audit.Controllers;
using Qtkd.Modules.Audit.Entities;
using Qtkd.Modules.Audit.Persistence;
using Qtkd.Modules.Contracts.Accountants;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;

namespace Qtkd.IntegrationTests;

/// <summary>
/// TASK-112 (PB-32): Integration tests cho API Audit Trail (phân quyền ADMIN-only, lọc, phân trang, bất biến).
/// </summary>
[Trait("Task", "112")]
public sealed class AuditTrailTask112ApiTests(QtkdWebApplicationFactory factory)
    : IClassFixture<QtkdWebApplicationFactory>
{
    private HttpClient CreateAuthenticatedClient(string roleCode, string username, params string[] permissions)
    {
        var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = username,
            FullName = $"Test {roleCode}"
        };
        var token = jwt.GenerateAccessToken(user, [roleCode], permissions);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<Guid> SeedContractAuditSequenceAsync(string marker)
    {
        var entityId = Guid.NewGuid();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();

        var baseTime = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        db.AuditLogs.AddRange(
            new AuditLog
            {
                EntityType = "Contract",
                EntityId = entityId.ToString(),
                Action = "Create",
                Actor = $"kd_{marker}",
                Timestamp = baseTime,
                BeforeJson = null,
                AfterJson = $$"""{"Title":"Ban đầu {{marker}}","Status":"Draft","ContractValue":100000000}""",
                CorrelationId = $"corr-create-{marker}"
            },
            new AuditLog
            {
                EntityType = "Contract",
                EntityId = entityId.ToString(),
                Action = "Update",
                Actor = $"kd_{marker}",
                Timestamp = baseTime.AddHours(1),
                BeforeJson = $$"""{"Title":"Ban đầu {{marker}}","Status":"Draft","ContractValue":100000000}""",
                AfterJson = $$"""{"Title":"Cập nhật {{marker}}","Status":"Draft","ContractValue":220000000}""",
                CorrelationId = $"corr-update-{marker}"
            },
            new AuditLog
            {
                EntityType = "Contract",
                EntityId = entityId.ToString(),
                Action = "Approve",
                Actor = $"gd_{marker}",
                Timestamp = baseTime.AddDays(1),
                BeforeJson = $$"""{"Title":"Cập nhật {{marker}}","Status":"UnderReview"}""",
                AfterJson = $$"""{"Title":"Cập nhật {{marker}}","Status":"Approved"}""",
                CorrelationId = $"corr-approve-{marker}"
            });

        await db.SaveChangesAsync();
        return entityId;
    }

    [Fact]
    public async Task GetLogs_Unauthenticated_Returns401Unauthorized()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/v1/audit/logs");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("STAFF")]
    [InlineData("MANAGER")]
    [InlineData("DIRECTOR")]
    public async Task GetLogs_NonAdminRoles_Return403Forbidden(string roleCode)
    {
        using var client = CreateAuthenticatedClient(roleCode, $"task112_{roleCode.ToLowerInvariant()}", "contract.read");
        var response = await client.GetAsync("/api/v1/audit/logs");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetLogs_AdminRole_FiltersAndPaginatesAccurately()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var entityId = await SeedContractAuditSequenceAsync(marker);
        using var admin = CreateAuthenticatedClient("ADMIN", "admin_task112");

        // Filter by entityId + pagination
        var page1 = await admin.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/audit/logs?entityId={entityId}&pageIndex=1&pageSize=2");
        Assert.NotNull(page1);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal("Approve", page1.Items[0].Action);
        Assert.Equal("Update", page1.Items[1].Action);

        var page2 = await admin.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/audit/logs?entityId={entityId}&pageIndex=2&pageSize=2");
        Assert.NotNull(page2);
        var last = Assert.Single(page2.Items);
        Assert.Equal("Create", last.Action);

        // Filter by action + actor
        var filtered = await admin.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/audit/logs?entityType=Contract&entityId={entityId}&action=Approve&actor=gd_{marker}");
        Assert.NotNull(filtered);
        var approveLog = Assert.Single(filtered.Items);
        Assert.Equal($"gd_{marker}", approveLog.Actor);
        Assert.Equal("Approve", approveLog.Action);

        // Filter by date range (2026-12-21 in UTC+7 captures Approve only for this entityId)
        var dateFiltered = await admin.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/audit/logs?entityId={entityId}&fromDate=2026-12-21&toDate=2026-12-21");
        Assert.NotNull(dateFiltered);
        Assert.Equal("Approve", Assert.Single(dateFiltered.Items).Action);
    }

    [Fact]
    public async Task GetByEntity_Unauthenticated_Returns401Unauthorized()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync($"/api/v1/audit/entity/Contract/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetByEntity_AuthenticatedUser_ReturnsImmutableHistoricalSnapshots()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var entityId = await SeedContractAuditSequenceAsync(marker);
        using var staff = CreateAuthenticatedClient("STAFF", $"staff_{marker}", "contract.read");

        var items = await staff.GetFromJsonAsync<List<AuditLogDto>>(
            $"/api/v1/audit/entity/Contract/{entityId}");

        Assert.NotNull(items);
        Assert.Equal(3, items.Count);
        Assert.Equal("Approve", items[0].Action);
        Assert.Equal("Update", items[1].Action);
        Assert.Equal("Create", items[2].Action);

        // Snapshot đầu tiên giữ nguyên giá trị thời điểm tạo, không bị ghi đè bởi lần Update/Approve sau
        var createSnapshot = JsonDocument.Parse(items[2].AfterJson!).RootElement;
        Assert.Equal($"Ban đầu {marker}", createSnapshot.GetProperty("Title").GetString());
        Assert.Equal("Draft", createSnapshot.GetProperty("Status").GetString());
        Assert.Equal(100_000_000m, createSnapshot.GetProperty("ContractValue").GetDecimal());

        var updateBefore = JsonDocument.Parse(items[1].BeforeJson!).RootElement;
        var updateAfter = JsonDocument.Parse(items[1].AfterJson!).RootElement;
        Assert.Equal($"Ban đầu {marker}", updateBefore.GetProperty("Title").GetString());
        Assert.Equal($"Cập nhật {marker}", updateAfter.GetProperty("Title").GetString());
    }

    [Fact]
    public async Task AssignAccountant_ViaServiceWithEfStore_RecordsImmutableAuditLog()
    {
        await using var contractsDb = new ContractsDbContext(
            new DbContextOptionsBuilder<ContractsDbContext>()
                .UseInMemoryDatabase($"T112Contracts_{Guid.NewGuid()}")
                .Options);
        await using var identityDb = new IdentityDbContext(
            new DbContextOptionsBuilder<IdentityDbContext>()
                .UseInMemoryDatabase($"T112Identity_{Guid.NewGuid()}")
                .Options);
        await using var auditDb = new AuditDbContext(
            new DbContextOptionsBuilder<AuditDbContext>()
                .UseInMemoryDatabase($"T112Audit_{Guid.NewGuid()}")
                .Options);

        var accountantService = new ContractAccountantService(
            contractsDb,
            new ContractAccountantAccess(identityDb),
            new EfContractAccountantStore(contractsDb, auditDb),
            TimeProvider.System);

        var accountingDept = new Department { Code = "TCKT", Name = "Tài chính kế toán" };
        var assignPermission = new Permission { Code = "contract.assign_accountant" };
        var managerRole = new Role
        {
            Code = "MANAGER",
            Name = "Trưởng phòng",
            RolePermissions = [new() { Permission = assignPermission }]
        };
        var manager = new User
        {
            Username = "t112_ktt_" + Guid.NewGuid().ToString("N")[..8],
            FullName = "Kế toán trưởng T112",
            Department = accountingDept,
            UserRoles = [new() { Role = managerRole }]
        };
        var accountant = new User
        {
            Username = "t112_kt_" + Guid.NewGuid().ToString("N")[..8],
            FullName = "Kế toán viên T112",
            Department = accountingDept
        };
        identityDb.Users.AddRange(manager, accountant);
        await identityDb.SaveChangesAsync();

        var contract = new Contract
        {
            Code = "HD-T112-" + Guid.NewGuid().ToString("N")[..6],
            CustomerId = Guid.NewGuid(),
            Title = "Hợp đồng kiểm thử gán kế toán",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            Status = ContractStatus.Approved,
            OwnerUserId = manager.Id
        };
        contractsDb.Contracts.Add(contract);
        await contractsDb.SaveChangesAsync();

        var dto = await accountantService.AssignAsync(
            manager.Id,
            contract.Id,
            new AssignContractAccountantRequest { PaymentOwnerUserId = accountant.Id },
            "corr-t112-assign");

        Assert.Equal(accountant.Id, dto.PaymentOwnerUserId);

        var auditLog = await auditDb.AuditLogs
            .AsNoTracking()
            .SingleAsync(a => a.EntityType == "Contract"
                              && a.EntityId == contract.Id.ToString()
                              && a.Action == "AssignAccountant");

        Assert.Equal("corr-t112-assign", auditLog.CorrelationId);
        Assert.Equal(accountant.Id, JsonDocument.Parse(auditLog.AfterJson!).RootElement.GetProperty("paymentOwnerUserId").GetGuid());
        Assert.Null(JsonDocument.Parse(auditLog.BeforeJson!).RootElement.GetProperty("paymentOwnerUserId").GetString());
    }
}
