using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Customers.Persistence;
using Qtkd.Modules.Identity.Configuration;
using Qtkd.Modules.Identity.Constants;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.IntegrationTests;

public class Sprint4HoangIntegrationTests : IClassFixture<QtkdWebApplicationFactory>
{
    private readonly QtkdWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public Sprint4HoangIntegrationTests(QtkdWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<string> TokenForAsync(Guid userId, string[] roles, string[] permissions)
    {
        using var scope = _factory.Services.CreateScope();
        var identityDb = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var user = await identityDb.Users.SingleAsync(u => u.Id == userId);
        var jwtOptions = scope.ServiceProvider.GetRequiredService<IOptions<JwtOptions>>();
        return new JwtTokenService(jwtOptions).GenerateAccessToken(user, roles, permissions);
    }

    private async Task ApproveAllPendingStepsAsync(string entityType, Guid entityId, string legalOrAcntToken, string directorToken)
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", legalOrAcntToken);
        var timeline = await _client.GetFromJsonAsync<WorkflowTimelineDto>($"/api/v1/workflow/{entityType}/{entityId}/timeline", JsonOptions);
        Assert.NotNull(timeline);

        var step1 = Assert.Single(timeline!.InProgressSteps);
        var approve1 = await _client.PostAsJsonAsync(
            $"/api/v1/workflow/{timeline.WorkflowInstanceId}/approve",
            new WorkflowDecisionRequest { StepInstanceId = step1.StepInstanceId, Comment = "Đồng ý bước 1" });
        Assert.True(approve1.IsSuccessStatusCode, await approve1.Content.ReadAsStringAsync());

        timeline = await _client.GetFromJsonAsync<WorkflowTimelineDto>($"/api/v1/workflow/{entityType}/{entityId}/timeline", JsonOptions);
        var step2 = Assert.Single(timeline!.InProgressSteps);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", directorToken);
        var approve2 = await _client.PostAsJsonAsync(
            $"/api/v1/workflow/{timeline.WorkflowInstanceId}/approve",
            new WorkflowDecisionRequest { StepInstanceId = step2.StepInstanceId, Comment = "Giám đốc phê duyệt" });
        Assert.True(approve2.IsSuccessStatusCode, await approve2.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Task105_107_108_EndToEnd_Lifecycle_Addenda_And_PaymentAdjustment_ShouldSucceed()
    {
        Guid contractId;
        Guid expiringContractId;
        using (var scope = _factory.Services.CreateScope())
        {
            var qtkdDb = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            await QtkdDataSeeder.SeedAsync(qtkdDb);

            var customersDb = scope.ServiceProvider.GetRequiredService<CustomersDbContext>();
            var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
            var customer = await customersDb.Customers.FirstAsync();

            var contract = new Contract
            {
                Id = Guid.CreateVersion7(),
                Code = $"HD-S4-{Random.Shared.Next(1000, 9999)}",
                CustomerId = customer.Id,
                Title = "Hợp đồng Sprint 4 E2E",
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 12, 31),
                ContractValue = 3_000_000_000m,
                Currency = "VND",
                PaymentTerms = "Thanh toán 30 ngày",
                ServiceTerms = "Bốc dỡ container",
                Status = ContractStatus.Approved,
                OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
                PaymentOwnerUserId = QtkdDataSeeder.Ids.UserNvKetoan1,
                CreatedAt = DateTimeOffset.UtcNow
            };

            var expiring = new Contract
            {
                Id = Guid.CreateVersion7(),
                Code = $"HD-EXP-{Random.Shared.Next(1000, 9999)}",
                CustomerId = customer.Id,
                Title = "Hợp đồng hết hạn test",
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 3, 31),
                ContractValue = 100_000_000m,
                Currency = "VND",
                Status = ContractStatus.Active,
                OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
                CreatedAt = DateTimeOffset.UtcNow
            };

            contractsDb.Contracts.AddRange(contract, expiring);
            await contractsDb.SaveChangesAsync();
            contractId = contract.Id;
            expiringContractId = expiring.Id;
        }

        var adminToken = await TokenForAsync(
            QtkdDataSeeder.Ids.UserAdmin,
            [RoleConstants.Admin],
            ["contract.assign_accountant", "pricing.manage", "production.manage", "production.unlock", "payment.manage", "payment.reconcile"]);
        var legalToken = await TokenForAsync(QtkdDataSeeder.Ids.UserTpPhapChe, [RoleConstants.Manager], []);
        var acntMgrToken = await TokenForAsync(QtkdDataSeeder.Ids.UserTpKetoan, [RoleConstants.Manager], []);
        var directorToken = await TokenForAsync(QtkdDataSeeder.Ids.UserGiamDoc, [RoleConstants.Director], []);
        var acntToken = await TokenForAsync(QtkdDataSeeder.Ids.UserNvKetoan1, [RoleConstants.Staff], ["payment.manage"]);
        var opsToken = await TokenForAsync(QtkdDataSeeder.Ids.UserNvKhaiThac, [RoleConstants.Staff], ["production.manage", "payment.reconcile"]);

        // 1. TASK-105: Job chuyển Approved -> Active và Active quá hạn -> Expired; Gia hạn & Hủy
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var dailyContractJob = await _client.PostAsync("/api/v1/contracts/jobs/run-daily-transitions?effectiveDate=2026-04-01", null);
        Assert.Equal(HttpStatusCode.OK, dailyContractJob.StatusCode);

        var mainContract = await _client.GetFromJsonAsync<ContractDto>($"/api/v1/contracts/{contractId}", JsonOptions);
        var expiredContract = await _client.GetFromJsonAsync<ContractDto>($"/api/v1/contracts/{expiringContractId}", JsonOptions);
        Assert.Equal(ContractStatus.Active, mainContract!.Status);
        Assert.Equal(ContractStatus.Expired, expiredContract!.Status);

        // Hủy hợp đồng hết hạn -> 409 Conflict; Gia hạn lại trước rồi mới Hủy thành công
        var cancelExpired = await _client.PostAsJsonAsync($"/api/v1/contracts/{expiringContractId}/cancel", new CancelContractRequest { Reason = "Thử hủy" });
        Assert.Equal(HttpStatusCode.Conflict, cancelExpired.StatusCode);

        var extendExpired = await _client.PostAsJsonAsync($"/api/v1/contracts/{expiringContractId}/extend", new ExtendContractRequest
        {
            NewEffectiveTo = new DateOnly(2027, 6, 30),
            Reason = "Gia hạn thử nghiệm"
        });
        Assert.Equal(HttpStatusCode.OK, extendExpired.StatusCode);
        var extendedDto = await extendExpired.Content.ReadFromJsonAsync<ContractDto>(JsonOptions);
        Assert.Equal(ContractStatus.Active, extendedDto!.Status);

        var cancelOk = await _client.PostAsJsonAsync($"/api/v1/contracts/{expiringContractId}/cancel", new CancelContractRequest { Reason = "Thanh lý theo thỏa thuận" });
        Assert.Equal(HttpStatusCode.OK, cancelOk.StatusCode);
        var cancelledDto = await cancelOk.Content.ReadFromJsonAsync<ContractDto>(JsonOptions);
        Assert.Equal(ContractStatus.Cancelled, cancelledDto!.Status);

        // 2. Tạo Bảng giá Active từ 01/01..31/12/2026 để test TASK-107 tách bảng giá theo phụ lục
        var createPriceRes = await _client.PostAsJsonAsync("/api/v1/pricing", new CreatePriceListRequest(
            contractId,
            null,
            "Bảng giá cảng Sprint 4",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));
        Assert.Equal(HttpStatusCode.Created, createPriceRes.StatusCode);
        var priceList = await createPriceRes.Content.ReadFromJsonAsync<PriceListDto>(JsonOptions);
        await _client.PostAsync($"/api/v1/pricing/{priceList!.Id}/submit", null);
        await _client.PostAsync($"/api/v1/pricing/{priceList.Id}/approve", null);
        await _client.PostAsync("/api/v1/pricing/jobs/run-daily-transitions?effectiveDate=2026-04-01", null);

        // 3. TASK-107: Tạo phụ lục PriceChange (01/07/2026 -> 990.000đ), duyệt qua Workflow, rồi chạy daily job ngày 01/07/2026
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var createAddRes = await _client.PostAsJsonAsync($"/api/v1/contracts/{contractId}/addenda", new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            EffectiveFrom = new DateOnly(2026, 7, 1),
            Description = "Tăng đơn giá BX_CONT_20 lên 990.000đ",
            PriceItems =
            [
                new CreateAddendumPriceItemRequest
                {
                    ServiceCode = "BX_CONT_20",
                    ServiceName = "Bốc xếp container 20ft",
                    Unit = "Container",
                    NewUnitPrice = 990_000m
                }
            ]
        });
        Assert.Equal(HttpStatusCode.Created, createAddRes.StatusCode);
        var addendum = await createAddRes.Content.ReadFromJsonAsync<ContractAddendumDto>(JsonOptions);

        using (var scope = _factory.Services.CreateScope())
        {
            var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
            contractsDb.ContractAttachments.Add(new ContractAttachment
            {
                Id = Guid.CreateVersion7(),
                ContractId = contractId,
                AddendumId = addendum!.Id,
                FileName = "addendum-s4.pdf",
                ContentType = "application/pdf",
                SizeBytes = 2048,
                StoragePath = "/tmp/addendum-s4.pdf",
                IsMainDocument = true,
                CreatedAt = DateTimeOffset.UtcNow
            });
            await contractsDb.SaveChangesAsync();
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var submitAddRes = await _client.PostAsJsonAsync($"/api/v1/contracts/{contractId}/addenda/{addendum!.Id}/submit", new SubmitContractRequest());
        Assert.Equal(HttpStatusCode.OK, submitAddRes.StatusCode);

        await ApproveAllPendingStepsAsync("Addendum", addendum.Id, legalToken, directorToken);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        await _client.PostAsync("/api/v1/contracts/jobs/run-daily-transitions?effectiveDate=2026-07-01", null);

        var appliedAddendum = await _client.GetFromJsonAsync<ContractAddendumDto>($"/api/v1/contracts/{contractId}/addenda/{addendum.Id}", JsonOptions);
        Assert.True(appliedAddendum!.IsApplied);
        Assert.Equal(ContractStatus.Active, appliedAddendum.Status);

        var effectiveTerms = await _client.GetFromJsonAsync<EffectiveContractTermsDto>($"/api/v1/contracts/{contractId}/effective-terms", JsonOptions);
        Assert.Contains(addendum.Code, effectiveTerms!.AppliedAddendumCodes);

        // 4. TASK-108: Tạo kỳ thanh toán T07/2026 (dùng đơn giá 990.000đ từ phụ lục!), duyệt bảng gốc -> tạo hồ sơ điều chỉnh -> gửi duyệt Workflow
        var periodRes = await _client.PostAsJsonAsync("/api/v1/production/periods", new CreateBillingPeriodRequest(
            contractId, "2026-07", "Kỳ 07/2026", new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31)));
        Assert.Equal(HttpStatusCode.Created, periodRes.StatusCode);
        var period = await periodRes.Content.ReadFromJsonAsync<BillingPeriodDto>(JsonOptions);

        using (var scope = _factory.Services.CreateScope())
        {
            var prodDb = scope.ServiceProvider.GetRequiredService<ProductionDbContext>();
            prodDb.Set<ProductionRecord>().Add(new ProductionRecord
            {
                Id = Guid.CreateVersion7(),
                ContractId = contractId,
                CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
                ServiceCatalogItemId = QtkdDataSeeder.Ids.ServiceBxCont20,
                UnitOfMeasureId = QtkdDataSeeder.Ids.UomContainer,
                ServiceCode = "BX_CONT_20",
                Unit = "Container",
                OccurredOn = new DateOnly(2026, 7, 10),
                Quantity = 2m,
                Source = "Manual",
                CreatedAt = DateTimeOffset.UtcNow
            });
            await prodDb.SaveChangesAsync();
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opsToken);
        var closeRes = await _client.PostAsync($"/api/v1/production/periods/{period!.Id}/close", null);
        Assert.Equal(HttpStatusCode.OK, closeRes.StatusCode);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", acntToken);
        var payRes = await _client.PostAsJsonAsync("/api/v1/payments", new CreatePaymentStatementRequest(contractId, period.Id));
        Assert.Equal(HttpStatusCode.Created, payRes.StatusCode);
        var originalStatement = await payRes.Content.ReadFromJsonAsync<PaymentStatementDto>(JsonOptions);
        Assert.Equal(1_980_000m, originalStatement!.TotalAmount); // 2 * 990.000đ từ phụ lục!

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opsToken);
        var reconcileRes = await _client.PostAsJsonAsync(
            $"/api/v1/payments/{originalStatement.Id}/reconcile",
            new ReconcilePaymentStatementRequest("KH đã xác nhận đối soát T07"));
        Assert.Equal(HttpStatusCode.OK, reconcileRes.StatusCode);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", acntToken);
        var submitPayRes = await _client.PostAsJsonAsync(
            $"/api/v1/payments/{originalStatement.Id}/submit",
            new SubmitPaymentStatementRequest("Gửi duyệt bảng gốc"));
        Assert.Equal(HttpStatusCode.OK, submitPayRes.StatusCode);

        await ApproveAllPendingStepsAsync("PaymentStatement", originalStatement.Id, acntMgrToken, directorToken);

        // Chặn sửa/hủy bản gốc; tạo hồ sơ điều chỉnh thành 3 cont
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", acntToken);
        var cancelOrigBlocked = await _client.PostAsJsonAsync(
            $"/api/v1/payments/{originalStatement.Id}/cancel",
            new CancelPaymentStatementRequest("Thử hủy bản gốc"));
        Assert.Equal(HttpStatusCode.Conflict, cancelOrigBlocked.StatusCode);

        var adjRes = await _client.PostAsJsonAsync(
            $"/api/v1/payments/{originalStatement.Id}/adjustments",
            new CreatePaymentAdjustmentRequest(
                "Bổ sung 1 container điều chỉnh kỳ 07/2026",
                [new CreatePaymentLineRequest("BX_CONT_20", "Bốc xếp container 20ft", "Container", 990_000m, 3m)]));
        Assert.True(adjRes.StatusCode == HttpStatusCode.Created, await adjRes.Content.ReadAsStringAsync());
        var adjustment = await adjRes.Content.ReadFromJsonAsync<PaymentStatementDto>(JsonOptions);
        Assert.True(adjustment!.IsAdjustment);
        Assert.Equal(originalStatement.Id, adjustment.OriginalStatementId);
        Assert.Equal(originalStatement.StatementNumber, adjustment.OriginalStatementNumber);
        Assert.Equal(2_970_000m, adjustment.TotalAmount);

        var submitAdjRes = await _client.PostAsJsonAsync(
            $"/api/v1/payments/{adjustment.Id}/submit",
            new SubmitPaymentStatementRequest("Trình duyệt hồ sơ điều chỉnh"));
        Assert.True(submitAdjRes.StatusCode == HttpStatusCode.OK, await submitAdjRes.Content.ReadAsStringAsync());

        await ApproveAllPendingStepsAsync("PaymentStatement", adjustment.Id, acntMgrToken, directorToken);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", acntToken);
        var allStatements = await _client.GetFromJsonAsync<List<PaymentStatementDto>>($"/api/v1/payments?contractId={contractId}", JsonOptions);
        Assert.Equal(2, allStatements!.Count);
        var approvedOrig = allStatements.Single(s => s.Id == originalStatement.Id);
        var approvedAdj = allStatements.Single(s => s.Id == adjustment.Id);
        Assert.Equal("Approved", approvedOrig.StatusName);
        Assert.Equal(1_980_000m, approvedOrig.TotalAmount);
        Assert.Equal("Approved", approvedAdj.StatusName);
        Assert.Equal(2_970_000m, approvedAdj.TotalAmount);
    }
}
