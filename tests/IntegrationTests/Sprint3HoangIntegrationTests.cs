using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Customers.Persistence;
using Qtkd.Modules.Identity.Configuration;
using Qtkd.Modules.Identity.Constants;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.IntegrationTests;

public class Sprint3HoangIntegrationTests : IClassFixture<QtkdWebApplicationFactory>
{
    private readonly QtkdWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public Sprint3HoangIntegrationTests(QtkdWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<(Guid ContractId, string AdminToken, string StaffToken)> SeedContextAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var qtkdDb = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        await QtkdDataSeeder.SeedAsync(qtkdDb);

        var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
        var customersDb = scope.ServiceProvider.GetRequiredService<CustomersDbContext>();

        var customer = await customersDb.Customers.FirstAsync();
        var contract = new Contract
        {
            Id = Guid.CreateVersion7(),
            Code = $"HD-2026-{Random.Shared.Next(1000, 9999)}",
            CustomerId = customer.Id,
            Title = "Hợp đồng Sprint 3 Test",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 1_000_000_000m,
            Currency = "VND",
            Status = ContractStatus.Active,
            OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            PaymentOwnerUserId = QtkdDataSeeder.Ids.UserAdmin,
            CreatedAt = DateTimeOffset.UtcNow
        };
        contractsDb.Contracts.Add(contract);
        await contractsDb.SaveChangesAsync();

        var jwtOptions = scope.ServiceProvider.GetRequiredService<IOptions<JwtOptions>>();
        var tokenService = new JwtTokenService(jwtOptions);

        var adminUser = new User
        {
            Id = QtkdDataSeeder.Ids.UserAdmin,
            Username = "admin",
            FullName = "Nguyễn Quản Trị",
            Email = "admin@qtkd.com",
            DepartmentId = QtkdDataSeeder.Ids.DeptQuanTriHeThong
        };
        var adminToken = tokenService.GenerateAccessToken(
            adminUser,
            [RoleConstants.Admin],
            ["pricing.manage", "production.manage", "production.unlock", "payment.manage", "payment.reconcile"]);

        var staffUser = new User
        {
            Id = QtkdDataSeeder.Ids.UserNvKhaiThac,
            Username = "nv_khaithac",
            FullName = "Vũ Khai Thác",
            Email = "kt@qtkd.com",
            DepartmentId = QtkdDataSeeder.Ids.DeptKhaiThac
        };
        var staffToken = tokenService.GenerateAccessToken(
            staffUser,
            [RoleConstants.Staff],
            ["production.manage", "payment.reconcile"]);

        return (contract.Id, adminToken, staffToken);
    }

    [Fact]
    public async Task EndToEnd_Pricing_Periods_Cancel_Reconcile_Submit_ShouldSucceed()
    {
        var (contractId, adminToken, staffToken) = await SeedContextAsync();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        // 1. Pricing CRUD + Versioning + Daily Job (TASK-69, TASK-73, TASK-76)
        var createPriceRes = await _client.PostAsJsonAsync("/api/v1/pricing", new CreatePriceListRequest(
            contractId,
            null,
            "Bảng giá cảng 2026",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));
        Assert.Equal(HttpStatusCode.Created, createPriceRes.StatusCode);
        var priceList = await createPriceRes.Content.ReadFromJsonAsync<PriceListDto>(JsonOptions);
        Assert.NotNull(priceList);

        var submitPriceRes = await _client.PostAsync($"/api/v1/pricing/{priceList!.Id}/submit", null);
        Assert.Equal(HttpStatusCode.OK, submitPriceRes.StatusCode);

        var approvePriceRes = await _client.PostAsync($"/api/v1/pricing/{priceList.Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approvePriceRes.StatusCode);

        var runJobRes = await _client.PostAsync("/api/v1/pricing/jobs/run-daily-transitions?effectiveDate=2026-06-01", null);
        Assert.Equal(HttpStatusCode.OK, runJobRes.StatusCode);

        var afterJob = await _client.GetFromJsonAsync<PriceListDto>($"/api/v1/pricing/{priceList.Id}", JsonOptions);
        Assert.Equal("Effective", afterJob!.StatusName);

        // Create v2 version
        var v2Res = await _client.PostAsJsonAsync($"/api/v1/pricing/{priceList.Id}/versions", new CreatePriceListVersionRequest(
            "Bảng giá cảng 2026 v2",
            new DateOnly(2026, 7, 1),
            new DateOnly(2026, 12, 31),
            null));
        Assert.Equal(HttpStatusCode.Created, v2Res.StatusCode);
        var v2 = await v2Res.Content.ReadFromJsonAsync<PriceListDto>(JsonOptions);
        Assert.Equal(2, v2!.Version);

        // 2. Billing Period Create, Overlap 409, Close, Unlock (TASK-83)
        var createPeriodRes = await _client.PostAsJsonAsync("/api/v1/production/periods", new CreateBillingPeriodRequest(
            contractId, "2026-01", "Kỳ 01/2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)));
        Assert.Equal(HttpStatusCode.Created, createPeriodRes.StatusCode);
        var period = await createPeriodRes.Content.ReadFromJsonAsync<BillingPeriodDto>(JsonOptions);
        Assert.NotNull(period);

        // Overlap check returns 409 on overlapping create
        var overlapPeriodRes = await _client.PostAsJsonAsync("/api/v1/production/periods", new CreateBillingPeriodRequest(
            contractId, "2026-01-B", "Kỳ chồng", new DateOnly(2026, 1, 15), new DateOnly(2026, 2, 15)));
        Assert.Equal(HttpStatusCode.Conflict, overlapPeriodRes.StatusCode);

        // Ghi nhận sản lượng thực tế trong kỳ (nhân viên Khai thác) để tính tiền bảng thanh toán (TASK-91)
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffToken);
        var createRecordRes = await _client.PostAsJsonAsync("/api/v1/production/records", new SaveProductionRecordRequest
        {
            ContractId = contractId,
            ServiceCatalogItemId = QtkdDataSeeder.Ids.ServiceBxCont20,
            UnitOfMeasureId = QtkdDataSeeder.Ids.UomContainer,
            OccurredOn = new DateOnly(2026, 1, 15),
            Quantity = 5m,
            Note = "Sản lượng kiểm thử Sprint 3"
        });
        Assert.Equal(HttpStatusCode.Created, createRecordRes.StatusCode);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var closePeriodRes = await _client.PostAsync($"/api/v1/production/periods/{period!.Id}/close", null);
        Assert.Equal(HttpStatusCode.OK, closePeriodRes.StatusCode);

        // Staff without production.unlock gets 403
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffToken);
        var staffUnlockRes = await _client.PostAsJsonAsync($"/api/v1/production/periods/{period.Id}/unlock", new UnlockBillingPeriodRequest("Xin mở"));
        Assert.Equal(HttpStatusCode.Forbidden, staffUnlockRes.StatusCode);

        // Admin unlocks with reason -> succeeds, then re-closes
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var adminUnlockRes = await _client.PostAsJsonAsync($"/api/v1/production/periods/{period.Id}/unlock", new UnlockBillingPeriodRequest("Bổ sung sản lượng"));
        Assert.Equal(HttpStatusCode.OK, adminUnlockRes.StatusCode);
        var unlockedPeriod = await adminUnlockRes.Content.ReadFromJsonAsync<BillingPeriodDto>(JsonOptions);
        Assert.Single(unlockedPeriod!.UnlockLogs);

        var recloseRes = await _client.PostAsync($"/api/v1/production/periods/{period.Id}/close", null);
        Assert.Equal(HttpStatusCode.OK, recloseRes.StatusCode);

        // 3. Payment Statement Create -> Cancel -> Recreate -> Reconcile -> Submit -> Workflow Timeline (TASK-92, TASK-93)
        var createPayRes = await _client.PostAsJsonAsync("/api/v1/payments", new CreatePaymentStatementRequest(contractId, period.Id));
        Assert.Equal(HttpStatusCode.Created, createPayRes.StatusCode);
        var pay1 = await createPayRes.Content.ReadFromJsonAsync<PaymentStatementDto>(JsonOptions);
        Assert.NotNull(pay1);

        // Cannot submit before Reconcile
        var earlySubmitRes = await _client.PostAsJsonAsync($"/api/v1/payments/{pay1!.Id}/submit", new SubmitPaymentStatementRequest("Submit sớm"));
        Assert.Equal(HttpStatusCode.Conflict, earlySubmitRes.StatusCode);

        // Cancel with reason (TASK-92)
        var cancelRes = await _client.PostAsJsonAsync($"/api/v1/payments/{pay1.Id}/cancel", new CancelPaymentStatementRequest("Cập nhật lại số lượng"));
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);

        // Recreate for same period after cancel
        var recreateRes = await _client.PostAsJsonAsync("/api/v1/payments", new CreatePaymentStatementRequest(contractId, period.Id));
        Assert.Equal(HttpStatusCode.Created, recreateRes.StatusCode);
        var pay2 = await recreateRes.Content.ReadFromJsonAsync<PaymentStatementDto>(JsonOptions);
        Assert.NotNull(pay2);

        // Reconcile (Khai thác) then Submit (Workflow) (TASK-93)
        var reconcileRes = await _client.PostAsJsonAsync($"/api/v1/payments/{pay2!.Id}/reconcile", new ReconcilePaymentStatementRequest("KH đã xác nhận đối soát"));
        Assert.Equal(HttpStatusCode.OK, reconcileRes.StatusCode);

        var submitPayRes = await _client.PostAsJsonAsync($"/api/v1/payments/{pay2.Id}/submit", new SubmitPaymentStatementRequest("Trình duyệt"));
        Assert.Equal(HttpStatusCode.OK, submitPayRes.StatusCode);
        var submittedPay = await submitPayRes.Content.ReadFromJsonAsync<PaymentStatementDto>(JsonOptions);
        Assert.Equal("Submitted", submittedPay!.StatusName);
        Assert.NotNull(submittedPay.WorkflowInstanceId);

        // Cannot cancel after Submitted
        var blockedCancelRes = await _client.PostAsJsonAsync($"/api/v1/payments/{pay2.Id}/cancel", new CancelPaymentStatementRequest("Hủy sau submit"));
        Assert.Equal(HttpStatusCode.Conflict, blockedCancelRes.StatusCode);

        // Workflow timeline has 2 steps (Quản lý Kế toán -> Ban Giám đốc)
        var timeline = await _client.GetFromJsonAsync<WorkflowTimelineDto>($"/api/v1/workflow/PaymentStatement/{pay2.Id}/timeline", JsonOptions);
        Assert.NotNull(timeline);
        Assert.Equal("Running", timeline!.InstanceStatus);
        Assert.Single(timeline.InProgressSteps);
        Assert.Single(timeline.RemainingSteps);
    }
}
