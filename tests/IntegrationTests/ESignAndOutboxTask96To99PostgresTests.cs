using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.ESign.DTOs;
using Qtkd.Modules.ESign.Entities;
using Qtkd.Modules.ESign.Persistence;
using Qtkd.Modules.ESign.Services;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Testcontainers.PostgreSql;

namespace Qtkd.IntegrationTests;

/// <summary>
/// Fixture PostgreSQL 16 thật (Testcontainers) cho bộ kiểm thử tích hợp Sprint 4:
/// TASK-96 (ESign API + migration esign.signing_sessions),
/// TASK-97 (Webhook HMAC + idempotent callback + retry),
/// TASK-99 (Outbox Pattern + Worker recovery khi dịch vụ ký tắt rồi bật lại).
/// </summary>
public sealed class ESignOutboxPostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("qtkd_sprint4_esign_outbox")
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
            builder.UseSetting("Outbox:Enabled", "false"); // Chủ động gọi OutboxProcessor trong test để kiểm soát thời điểm retry
            builder.UseSetting("Outbox:BaseRetryDelaySeconds", "1");
            builder.ConfigureTestServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
            });
        });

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

[Trait("Task", "96")]
[Trait("Task", "97")]
[Trait("Task", "99")]
[Trait("Database", "PostgreSQL")]
[Trait("Category", "Testcontainers")]
public sealed class ESignAndOutboxTask96To99PostgresTests(ESignOutboxPostgresFixture fixture)
    : IClassFixture<ESignOutboxPostgresFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private HttpClient CreateAuthenticatedClient(Guid userId)
    {
        var client = fixture.Factory.CreateClient();
        using var scope = fixture.Factory.Services.CreateScope();
        var identityDb = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var user = identityDb.Users.Single(u => u.Id == userId);
        var token = jwt.GenerateAccessToken(user, ["STAFF"], ["payment.manage"]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<PaymentStatement> SeedPaymentStatementAsync(PaymentStatementStatus status)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();

        var contract = new Contract
        {
            Id = Guid.CreateVersion7(),
            Code = $"HD-ES-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
            Title = "Hợp đồng kiểm thử ký điện tử Sprint 4",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
            OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            PaymentOwnerUserId = QtkdDataSeeder.Ids.UserNvKetoan1,
            Status = ContractStatus.Active,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 100_000_000m
        };
        contractsDb.Contracts.Add(contract);
        await contractsDb.SaveChangesAsync();

        var statement = new PaymentStatement
        {
            Id = Guid.CreateVersion7(),
            StatementNumber = $"BTT-ES-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
            ContractId = contract.Id,
            CustomerId = contract.CustomerId,
            PeriodId = Guid.CreateVersion7(),
            PeriodCode = "KY-2026-03",
            PeriodName = "Kỳ tháng 03/2026",
            TotalAmount = 10_000_000m,
            VatAmount = 1_000_000m,
            GrandTotal = 11_000_000m,
            Status = status,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = QtkdDataSeeder.Ids.UserNvKetoan1,
            Lines =
            [
                new PaymentLine
                {
                    Id = Guid.CreateVersion7(),
                    ServiceCode = "BX_CONT_20",
                    ServiceName = "Bốc xếp container 20ft",
                    Unit = "Container",
                    UnitPrice = 1_000_000m,
                    Quantity = 10m,
                    Amount = 10_000_000m,
                    VatRate = 0.10m,
                    VatAmount = 1_000_000m,
                    LineTotal = 11_000_000m
                }
            ]
        };

        paymentsDb.Statements.Add(statement);
        await paymentsDb.SaveChangesAsync();
        return statement;
    }

    [Fact]
    public async Task ESignHttpFlow_RejectUnapproved_VerifyHmac_FailedThenRetry_AndIdempotentSignedWebhook()
    {
        var provider = fixture.Factory.Services.GetRequiredService<ISimulatedESignProvider>();
        provider.IsTemporarilyUnavailable = false;
        var webhookSecret = fixture.Factory.Services.GetRequiredService<IOptions<ESignOptions>>().Value.WebhookSecret;

        using var authClient = CreateAuthenticatedClient(QtkdDataSeeder.Ids.UserNvKetoan1);
        using var webhookClient = fixture.Factory.CreateClient();

        // 1. Bảng thanh toán chưa Approved (Calculated) -> bị chặn 409 PAY-06
        var unapproved = await SeedPaymentStatementAsync(PaymentStatementStatus.Calculated);
        var blockedResp = await authClient.PostAsJsonAsync("/api/v1/esign/sessions", new SendESignRequest(
            unapproved.Id, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"));
        Assert.Equal(HttpStatusCode.Conflict, blockedResp.StatusCode);

        // 2. Bảng thanh toán đã Approved -> gửi ký thành công 201 Created (Signing)
        var approved = await SeedPaymentStatementAsync(PaymentStatementStatus.Approved);
        var sendResp = await authClient.PostAsJsonAsync("/api/v1/esign/sessions", new SendESignRequest(
            approved.Id, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"));
        Assert.Equal(HttpStatusCode.Created, sendResp.StatusCode);
        var session1 = (await sendResp.Content.ReadFromJsonAsync<EsignSessionDto>(JsonOptions))!;
        Assert.Equal(EsignSessionStatus.Signing, session1.Status);
        Assert.Equal(1, session1.AttemptNumber);

        // 3. Webhook sai HMAC -> 401 Unauthorized
        var badBody = JsonSerializer.Serialize(new ESignWebhookPayload("evt-pg-bad", session1.Id, session1.ProviderSessionId, "Signed"), JsonOptions);
        using (var badReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/esign/webhook")
        {
            Content = new StringContent(badBody, Encoding.UTF8, "application/json")
        })
        {
            badReq.Headers.Add(ESignHmacSigner.SignatureHeaderName, "sha256=deadbeef");
            var badResp = await webhookClient.SendAsync(badReq);
            Assert.Equal(HttpStatusCode.Unauthorized, badResp.StatusCode);
        }

        // 4. Webhook đúng HMAC báo Failed -> lưu lý do, PaymentStatement vẫn Approved
        var failedBody = JsonSerializer.Serialize(
            new ESignWebhookPayload($"evt-pg-fail-{Guid.NewGuid():N}", session1.Id, session1.ProviderSessionId, "Failed", null, "Lỗi kết nối HSM"),
            JsonOptions);
        using (var failReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/esign/webhook")
        {
            Content = new StringContent(failedBody, Encoding.UTF8, "application/json")
        })
        {
            failReq.Headers.Add(ESignHmacSigner.SignatureHeaderName, ESignHmacSigner.ComputeSignature(failedBody, webhookSecret));
            var failResp = await webhookClient.SendAsync(failReq);
            Assert.Equal(HttpStatusCode.OK, failResp.StatusCode);
        }

        // 5. Thử ký lại -> tạo phiên mới AttemptNumber = 2
        var retryResp = await authClient.PostAsJsonAsync($"/api/v1/esign/sessions/{session1.Id}/retry", new RetryESignRequest());
        Assert.Equal(HttpStatusCode.Created, retryResp.StatusCode);
        var session2 = (await retryResp.Content.ReadFromJsonAsync<EsignSessionDto>(JsonOptions))!;
        Assert.Equal(2, session2.AttemptNumber);
        Assert.Equal(session1.Id, session2.PreviousSessionId);
        Assert.Equal(EsignSessionStatus.Signing, session2.Status);

        // 6. Webhook Signed hợp lệ gửi trùng 2 lần -> lần 1 xử lý, lần 2 idempotent (IsDuplicate=true)
        var signedEventId = $"evt-pg-sign-{Guid.NewGuid():N}";
        var signedBody = JsonSerializer.Serialize(
            new ESignWebhookPayload(signedEventId, session2.Id, session2.ProviderSessionId, "Signed", DateTimeOffset.UtcNow),
            JsonOptions);
        var signedSig = ESignHmacSigner.ComputeSignature(signedBody, webhookSecret);

        ESignWebhookResultDto firstWebhook;
        using (var req1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/esign/webhook")
        {
            Content = new StringContent(signedBody, Encoding.UTF8, "application/json")
        })
        {
            req1.Headers.Add(ESignHmacSigner.SignatureHeaderName, signedSig);
            var resp1 = await webhookClient.SendAsync(req1);
            Assert.Equal(HttpStatusCode.OK, resp1.StatusCode);
            firstWebhook = (await resp1.Content.ReadFromJsonAsync<ESignWebhookResultDto>(JsonOptions))!;
        }
        Assert.False(firstWebhook.IsDuplicate);
        Assert.Equal("Signed", firstWebhook.SessionStatus);

        ESignWebhookResultDto duplicateWebhook;
        using (var req2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/esign/webhook")
        {
            Content = new StringContent(signedBody, Encoding.UTF8, "application/json")
        })
        {
            req2.Headers.Add(ESignHmacSigner.SignatureHeaderName, signedSig);
            var resp2 = await webhookClient.SendAsync(req2);
            Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
            duplicateWebhook = (await resp2.Content.ReadFromJsonAsync<ESignWebhookResultDto>(JsonOptions))!;
        }
        Assert.True(duplicateWebhook.IsDuplicate);

        // Kiểm tra DB PostgreSQL thật: PaymentStatement đã chuyển Signed, EsignSession #2 Signed với ProcessedWebhookCount = 1
        using var verifyScope = fixture.Factory.Services.CreateScope();
        var paymentsDb = verifyScope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        var esignDb = verifyScope.ServiceProvider.GetRequiredService<ESignDbContext>();

        var persistedPayment = await paymentsDb.Statements.AsNoTracking().SingleAsync(s => s.Id == approved.Id);
        Assert.Equal(PaymentStatementStatus.Signed, persistedPayment.Status);

        var persistedSession2 = await esignDb.Sessions.AsNoTracking().SingleAsync(s => s.Id == session2.Id);
        Assert.Equal(EsignSessionStatus.Signed, persistedSession2.Status);
        Assert.Equal(1, persistedSession2.ProcessedWebhookCount);
    }

    [Fact]
    public async Task OutboxPostgresRecovery_WhenESignOutageRecovers_ShouldDeliverOnceWithoutLoss()
    {
        var provider = fixture.Factory.Services.GetRequiredService<ISimulatedESignProvider>();
        var approved = await SeedPaymentStatementAsync(PaymentStatementStatus.Approved);
        using var authClient = CreateAuthenticatedClient(QtkdDataSeeder.Ids.UserNvKetoan1);

        try
        {
            // 1. Tắt dịch vụ ký mô phỏng -> gửi ký lưu phiên Pending + bản ghi outbox_messages trên PostgreSQL
            provider.IsTemporarilyUnavailable = true;
            var sendResp = await authClient.PostAsJsonAsync("/api/v1/esign/sessions", new SendESignRequest(
                approved.Id, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"));
            Assert.Equal(HttpStatusCode.Created, sendResp.StatusCode);
            var pendingSession = (await sendResp.Content.ReadFromJsonAsync<EsignSessionDto>(JsonOptions))!;
            Assert.Equal(EsignSessionStatus.Pending, pendingSession.Status);

            // 2. Worker chạy lần 1 khi dịch vụ vẫn tắt -> retry_count tăng lên 1, trạng thái Failed
            using (var scope1 = fixture.Factory.Services.CreateScope())
            {
                var processor = scope1.ServiceProvider.GetRequiredService<OutboxProcessor>();
                var summary1 = await processor.ProcessDueMessagesAsync();
                Assert.True(summary1.RetriedCount >= 1);
            }

            // 3. Bật lại dịch vụ ký, đợi qua backoff 1 giây -> Worker chạy lần 2 xử lý thành công
            provider.IsTemporarilyUnavailable = false;
            await Task.Delay(TimeSpan.FromMilliseconds(1200));

            using (var scope2 = fixture.Factory.Services.CreateScope())
            {
                var processor = scope2.ServiceProvider.GetRequiredService<OutboxProcessor>();
                var summary2 = await processor.ProcessDueMessagesAsync();
                Assert.True(summary2.ProcessedCount >= 1);
            }

            // 4. Kiểm tra PostgreSQL thật: phiên ký tự động chuyển Signing và Outbox đã Processed
            using var verifyScope = fixture.Factory.Services.CreateScope();
            var esignDb = verifyScope.ServiceProvider.GetRequiredService<ESignDbContext>();
            var outboxDb = verifyScope.ServiceProvider.GetRequiredService<OutboxDbContext>();

            var recoveredSession = await esignDb.Sessions.AsNoTracking().SingleAsync(s => s.Id == pendingSession.Id);
            Assert.Equal(EsignSessionStatus.Signing, recoveredSession.Status);
            Assert.False(string.IsNullOrWhiteSpace(recoveredSession.ProviderSessionId));

            var outboxRow = await outboxDb.Messages.AsNoTracking()
                .SingleAsync(m => m.IdempotencyKey == $"esign-dispatch:{pendingSession.Id}");
            Assert.Equal(OutboxMessageStatus.Processed, outboxRow.Status);
            Assert.Equal(1, outboxRow.RetryCount);
            Assert.NotNull(outboxRow.ProcessedAt);
        }
        finally
        {
            provider.IsTemporarilyUnavailable = false;
        }
    }
}
