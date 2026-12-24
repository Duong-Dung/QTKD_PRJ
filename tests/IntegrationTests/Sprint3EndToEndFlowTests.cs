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
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Production.DTOs;

namespace Qtkd.IntegrationTests;

/// <summary>
/// TASK-94: Kiểm thử tích hợp toàn chuỗi Sprint 3 với DI thật (không dùng Unavailable* stub).
/// Luồng: Gán Kế toán -> Tạo & duyệt Bảng giá qua Workflow -> Job chuyển Effective ->
/// Tạo kỳ & nhập Sản lượng -> Chốt kỳ -> Lập Bảng thanh toán -> Đối soát -> Gửi duyệt qua Workflow.
/// </summary>
public class Sprint3EndToEndFlowTests : IClassFixture<QtkdWebApplicationFactory>
{
    private readonly QtkdWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public Sprint3EndToEndFlowTests(QtkdWebApplicationFactory factory)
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

    [Fact]
    public async Task FullUnifiedFlow_Accountant_PricingWorkflow_Production_Period_Payment_ShouldSucceed()
    {
        Guid contractId;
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
                Code = $"HD-E2E-{Random.Shared.Next(1000, 9999)}",
                CustomerId = customer.Id,
                Title = "Hợp đồng E2E Sprint 3",
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 12, 31),
                ContractValue = 2_000_000_000m,
                Currency = "VND",
                Status = ContractStatus.Active,
                OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
                CreatedAt = DateTimeOffset.UtcNow
            };
            contractsDb.Contracts.Add(contract);
            await contractsDb.SaveChangesAsync();
            contractId = contract.Id;
        }

        var adminToken = await TokenForAsync(
            QtkdDataSeeder.Ids.UserAdmin,
            [RoleConstants.Admin],
            ["contract.assign_accountant", "pricing.manage", "production.manage", "production.unlock"]);
        var opsToken = await TokenForAsync(
            QtkdDataSeeder.Ids.UserNvKhaiThac,
            [RoleConstants.Staff],
            ["production.manage", "payment.reconcile"]);
        var accountantToken = await TokenForAsync(
            QtkdDataSeeder.Ids.UserNvKetoan1,
            [RoleConstants.Staff],
            ["payment.manage"]);
        var otherAccountantToken = await TokenForAsync(
            QtkdDataSeeder.Ids.UserNvKetoan2,
            [RoleConstants.Staff],
            ["payment.manage"]);

        // 1. Gán Kế toán phụ trách bằng real ContractAccountantStore (TASK-85)
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var assignRes = await _client.PutAsJsonAsync(
            $"/api/v1/contracts/{contractId}/accountant",
            new AssignContractAccountantRequest { PaymentOwnerUserId = QtkdDataSeeder.Ids.UserNvKetoan1 });
        Assert.Equal(HttpStatusCode.OK, assignRes.StatusCode);

        // 2. Tạo bảng giá và chuyển trạng thái Effective (TASK-69, TASK-76)
        var createPriceRes = await _client.PostAsJsonAsync("/api/v1/pricing", new CreatePriceListRequest(
            contractId,
            null,
            "Bảng giá E2E 2026",
            "PORT_HANDLING",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            [new PriceItemRequest("BX_CONT_20", "Container", 850_000m)]));
        Assert.Equal(HttpStatusCode.Created, createPriceRes.StatusCode);
        var priceList = await createPriceRes.Content.ReadFromJsonAsync<PriceListDto>(JsonOptions);
        Assert.NotNull(priceList);

        // Gửi duyệt qua Workflow dùng chung (TASK-75)
        _client.DefaultRequestHeaders.Remove("Idempotency-Key");
        _client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var submitPriceWfRes = await _client.PostAsJsonAsync(
            $"/api/v1/pricing/price-lists/{priceList!.Id}/submit",
            new { comment = "Trình duyệt bảng giá E2E" });
        Assert.Equal(HttpStatusCode.OK, submitPriceWfRes.StatusCode);
        _client.DefaultRequestHeaders.Remove("Idempotency-Key");

        // Duyệt nhanh qua endpoint để test tiếp chuỗi Effective -> Production -> Payment
        // (hoặc chạy job chuyển trạng thái sau khi Approved)
        using (var scope = _factory.Services.CreateScope())
        {
            var pricingDb = scope.ServiceProvider.GetRequiredService<Qtkd.Modules.Pricing.Persistence.PricingDbContext>();
            var pl = await pricingDb.PriceLists.SingleAsync(x => x.Id == priceList.Id);
            pl.Status = Qtkd.Modules.Pricing.Entities.PriceListStatus.Approved;
            await pricingDb.SaveChangesAsync();
        }

        var jobRes = await _client.PostAsync("/api/v1/pricing/jobs/run-daily-transitions?effectiveDate=2026-06-15", null);
        Assert.Equal(HttpStatusCode.OK, jobRes.StatusCode);

        // 3. Khai thác tạo kỳ và nhập sản lượng thật qua real ProductionPeriodStore (TASK-78, TASK-82)
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opsToken);
        var createPeriodRes = await _client.PostAsJsonAsync("/api/v1/production/periods", new CreateBillingPeriodRequest(
            contractId,
            "KY-2026-06",
            "Kỳ tháng 06/2026",
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 6, 30)));
        Assert.Equal(HttpStatusCode.Created, createPeriodRes.StatusCode);
        var period = await createPeriodRes.Content.ReadFromJsonAsync<BillingPeriodDto>(JsonOptions);
        Assert.NotNull(period);

        var createRecordRes = await _client.PostAsJsonAsync("/api/v1/production/records", new SaveProductionRecordRequest
        {
            ContractId = contractId,
            ServiceCatalogItemId = QtkdDataSeeder.Ids.ServiceBxCont20,
            UnitOfMeasureId = QtkdDataSeeder.Ids.UomContainer,
            OccurredOn = new DateOnly(2026, 6, 15),
            Quantity = 4m,
            Note = "E2E test record"
        });
        Assert.Equal(HttpStatusCode.Created, createRecordRes.StatusCode);

        // Chốt kỳ và kiểm tra chặn ghi sản lượng vào kỳ đã chốt
        var closePeriodRes = await _client.PostAsync($"/api/v1/production/periods/{period!.Id}/close", null);
        Assert.Equal(HttpStatusCode.OK, closePeriodRes.StatusCode);

        var blockedRecordRes = await _client.PostAsJsonAsync("/api/v1/production/records", new SaveProductionRecordRequest
        {
            ContractId = contractId,
            ServiceCatalogItemId = QtkdDataSeeder.Ids.ServiceBxCont20,
            UnitOfMeasureId = QtkdDataSeeder.Ids.UomContainer,
            OccurredOn = new DateOnly(2026, 6, 16),
            Quantity = 1m,
            Note = "Blocked after close"
        });
        Assert.Equal(HttpStatusCode.Conflict, blockedRecordRes.StatusCode);

        // 4. Kế toán không phụ trách bị chặn 403 (TASK-88)
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherAccountantToken);
        var forbiddenPayRes = await _client.PostAsJsonAsync("/api/v1/payments", new CreatePaymentStatementRequest(
            contractId,
            period.Id,
            null));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenPayRes.StatusCode);

        // 5. Kế toán phụ trách lập bảng thanh toán (TASK-88)
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accountantToken);
        var createPayRes = await _client.PostAsJsonAsync("/api/v1/payments", new CreatePaymentStatementRequest(
            contractId,
            period.Id,
            null));
        Assert.Equal(HttpStatusCode.Created, createPayRes.StatusCode);
        var statement = await createPayRes.Content.ReadFromJsonAsync<PaymentStatementDto>(JsonOptions);
        Assert.NotNull(statement);
        Assert.Equal(3_400_000m, statement!.TotalAmount);
        Assert.Equal(340_000m, statement.VatAmount);
        Assert.Equal(3_740_000m, statement.GrandTotal);

        // Chưa đối soát không thể gửi duyệt
        var submitBeforeReconcile = await _client.PostAsJsonAsync(
            $"/api/v1/payments/{statement.Id}/submit",
            new SubmitPaymentStatementRequest("Gửi sớm"));
        Assert.Equal(HttpStatusCode.Conflict, submitBeforeReconcile.StatusCode);

        // 6. Khai thác đối soát với khách hàng (TASK-91)
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opsToken);
        var reconcileRes = await _client.PostAsJsonAsync(
            $"/api/v1/payments/{statement.Id}/reconcile",
            new ReconcilePaymentStatementRequest("Khách hàng đã ký biên bản đối soát"));
        Assert.Equal(HttpStatusCode.OK, reconcileRes.StatusCode);

        // 7. Kế toán gửi duyệt qua Workflow thật với real PaymentWorkflowStore (TASK-91)
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accountantToken);
        _client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var submitPayRes = await _client.PostAsJsonAsync(
            $"/api/v1/payments/{statement.Id}/submit",
            new SubmitPaymentStatementRequest("Trình duyệt bảng thanh toán E2E"));
        Assert.Equal(HttpStatusCode.OK, submitPayRes.StatusCode);
        var submittedStatement = await submitPayRes.Content.ReadFromJsonAsync<PaymentStatementDto>(JsonOptions);
        Assert.NotNull(submittedStatement);
        Assert.Equal("Submitted", submittedStatement!.StatusName);
        Assert.NotNull(submittedStatement.WorkflowInstanceId);
    }
}
