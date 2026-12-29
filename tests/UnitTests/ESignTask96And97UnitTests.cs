using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.Modules.ESign.DTOs;
using Qtkd.Modules.ESign.Entities;
using Qtkd.Modules.ESign.Persistence;
using Qtkd.Modules.ESign.Services;

namespace Qtkd.UnitTests;

[Trait("Task", "96")]
[Trait("Task", "97")]
public sealed class ESignTask96And97UnitTests
{
    private const string TestSecret = "unit-test-hmac-secret-2026";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    private sealed class StubPaymentSigningLookup : IPaymentSigningLookupService
    {
        public Dictionary<Guid, PaymentSigningInfoDto> Payments { get; } = new();
        public List<Guid> SignedPaymentIds { get; } = [];

        public void Add(Guid id, string status, string number = "BTT-HD01-KY03")
        {
            Payments[id] = new PaymentSigningInfoDto(
                id,
                number,
                Guid.NewGuid(),
                Guid.NewGuid(),
                status,
                10_000_000m,
                $"{id:N}|{number}|10000000");
        }

        public Task<PaymentSigningInfoDto?> GetPaymentForSigningAsync(Guid paymentStatementId, CancellationToken ct = default)
            => Task.FromResult(Payments.GetValueOrDefault(paymentStatementId));

        public Task MarkSignedAsync(Guid paymentStatementId, DateTimeOffset signedAt, Guid? actorUserId, CancellationToken ct = default)
        {
            SignedPaymentIds.Add(paymentStatementId);
            if (Payments.TryGetValue(paymentStatementId, out var existing))
            {
                Payments[paymentStatementId] = existing with { Status = "Signed" };
            }
            return Task.CompletedTask;
        }
    }

    private static (ESignDbContext ESignDb, OutboxDbContext OutboxDb, StubPaymentSigningLookup Payments, SimulatedESignProvider Provider, MutableTimeProvider Clock, ESignService Service)
        CreateHarness()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var esignDb = new ESignDbContext(new DbContextOptionsBuilder<ESignDbContext>()
            .UseInMemoryDatabase($"ESignUnit_{suffix}").Options);
        var outboxDb = new OutboxDbContext(new DbContextOptionsBuilder<OutboxDbContext>()
            .UseInMemoryDatabase($"OutboxESignUnit_{suffix}").Options);

        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 4, 1, 9, 0, 0, TimeSpan.Zero));
        var payments = new StubPaymentSigningLookup();
        var provider = new SimulatedESignProvider(clock);
        var esignOpts = Options.Create(new ESignOptions
        {
            WebhookSecret = TestSecret,
            ProviderName = "QTKD-ESign-Simulator",
            DefaultCallbackUrl = "/api/v1/esign/webhook"
        });
        var outboxOpts = Options.Create(new OutboxOptions { MaxRetries = 5, BaseRetryDelaySeconds = 10 });
        var publisher = new OutboxPublisher(outboxDb, outboxOpts, clock);

        var service = new ESignService(
            esignDb,
            payments,
            provider,
            esignOpts,
            clock,
            NullLogger<ESignService>.Instance,
            publisher);

        return (esignDb, outboxDb, payments, provider, clock, service);
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("Calculated")]
    [InlineData("Reconciled")]
    [InlineData("Submitted")]
    [InlineData("Rejected")]
    [InlineData("Cancelled")]
    public async Task SendForSigningAsync_NonApprovedPayment_ShouldRejectWithPay06(string status)
    {
        var (esignDb, outboxDb, payments, _, _, service) = CreateHarness();
        await using var _ = esignDb;
        await using var __ = outboxDb;

        var paymentId = Guid.NewGuid();
        payments.Add(paymentId, status);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => service.SendForSigningAsync(
            new SendESignRequest(paymentId, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"),
            Guid.NewGuid()));

        Assert.Contains("PAY-06", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await esignDb.Sessions.CountAsync());
    }

    [Fact]
    public async Task SendForSigningAsync_ApprovedPayment_ShouldCreateSigningSessionAndBlockDuplicate()
    {
        var (esignDb, outboxDb, payments, _, _, service) = CreateHarness();
        await using var _ = esignDb;
        await using var __ = outboxDb;

        var paymentId = Guid.NewGuid();
        payments.Add(paymentId, "Approved", "BTT-HD01-202603");

        var session = await service.SendForSigningAsync(
            new SendESignRequest(paymentId, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"),
            Guid.NewGuid());

        Assert.Equal(EsignSessionStatus.Signing, session.Status);
        Assert.Equal(1, session.AttemptNumber);
        Assert.False(string.IsNullOrWhiteSpace(session.ProviderSessionId));
        Assert.Equal(64, session.DocumentHash.Length); // SHA-256 hex

        // Trạng thái bảng thanh toán vẫn tách riêng (vẫn là Approved cho tới khi webhook Signed về)
        Assert.Equal("Approved", payments.Payments[paymentId].Status);

        // Chặn tạo trùng phiên ký khi đã có phiên đang chờ ký
        await Assert.ThrowsAsync<ConflictException>(() => service.SendForSigningAsync(
            new SendESignRequest(paymentId, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"),
            Guid.NewGuid()));
    }

    [Fact]
    public async Task ProcessWebhookAsync_InvalidOrMissingHmacSignature_ShouldReturnUnauthorized()
    {
        var (esignDb, outboxDb, payments, _, _, service) = CreateHarness();
        await using var _ = esignDb;
        await using var __ = outboxDb;

        var paymentId = Guid.NewGuid();
        payments.Add(paymentId, "Approved");
        var session = await service.SendForSigningAsync(
            new SendESignRequest(paymentId, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"),
            Guid.NewGuid());

        var body = JsonSerializer.Serialize(new ESignWebhookPayload("evt-bad-1", session.Id, session.ProviderSessionId, "Signed"), JsonOptions);

        await Assert.ThrowsAsync<UnauthorizedException>(() => service.ProcessWebhookAsync(body, null));
        await Assert.ThrowsAsync<UnauthorizedException>(() => service.ProcessWebhookAsync(body, "sha256=invalid-signature"));

        // Phiên ký không bị thay đổi sau khi chữ ký bị từ chối
        var unchanged = await service.GetSessionByIdAsync(session.Id);
        Assert.Equal(EsignSessionStatus.Signing, unchanged.Status);
    }

    [Fact]
    public async Task ProcessWebhookAsync_ValidHmacSigned_AndDuplicateCallback_ShouldBeIdempotent()
    {
        var (esignDb, outboxDb, payments, _, _, service) = CreateHarness();
        await using var _ = esignDb;
        await using var __ = outboxDb;

        var paymentId = Guid.NewGuid();
        payments.Add(paymentId, "Approved");
        var session = await service.SendForSigningAsync(
            new SendESignRequest(paymentId, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"),
            Guid.NewGuid());

        var payload = new ESignWebhookPayload(
            EventId: "evt-signed-001",
            SessionId: session.Id,
            ProviderSessionId: session.ProviderSessionId,
            Status: "Signed",
            SignedAt: new DateTimeOffset(2026, 4, 1, 9, 5, 0, TimeSpan.Zero));
        var rawBody = JsonSerializer.Serialize(payload, JsonOptions);
        var signature = ESignHmacSigner.ComputeSignature(rawBody, TestSecret);

        // Lần 1: cập nhật Signed + đồng bộ PaymentStatement + đẩy Outbox ESign.SessionSigned
        var first = await service.ProcessWebhookAsync(rawBody, signature);
        Assert.False(first.IsDuplicate);
        Assert.Equal("Signed", first.SessionStatus);
        Assert.Single(payments.SignedPaymentIds);
        Assert.Equal("Signed", payments.Payments[paymentId].Status);

        // Lần 2 & Lần 3 gửi trùng cùng EventId (APR-06, PAY-07): trả 200 idempotent, không sửa dữ liệu
        var second = await service.ProcessWebhookAsync(rawBody, signature);
        var third = await service.ProcessWebhookAsync(rawBody, signature);
        Assert.True(second.IsDuplicate);
        Assert.True(third.IsDuplicate);
        Assert.Equal("Signed", second.SessionStatus);
        Assert.Single(payments.SignedPaymentIds); // Không gọi MarkSignedAsync thêm lần nào

        var updated = await service.GetSessionByIdAsync(session.Id);
        Assert.Equal(1, updated.ProcessedWebhookCount);
        Assert.Equal("evt-signed-001", updated.LastWebhookEventId);

        // Kiểm tra Outbox chỉ phát đúng 1 sự kiện ESign.SessionSigned
        var outboxEvents = await outboxDb.Messages.Where(m => m.EventType == OutboxEventTypes.ESignSessionSigned).ToListAsync();
        Assert.Single(outboxEvents);
    }

    [Theory]
    [InlineData("Failed", "Chứng thư số USB Token hết hạn")]
    [InlineData("Cancelled", "Người ký hủy phiên ký điện tử")]
    public async Task ProcessWebhookAsync_FailedOrCancelled_ShouldPreserveReasonAndAllowRetry(string status, string reason)
    {
        var (esignDb, outboxDb, payments, _, _, service) = CreateHarness();
        await using var _ = esignDb;
        await using var __ = outboxDb;

        var paymentId = Guid.NewGuid();
        payments.Add(paymentId, "Approved");
        var session1 = await service.SendForSigningAsync(
            new SendESignRequest(paymentId, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"),
            Guid.NewGuid());

        var rawBody = JsonSerializer.Serialize(
            new ESignWebhookPayload($"evt-{status}-1", session1.Id, session1.ProviderSessionId, status, null, reason),
            JsonOptions);
        var signature = ESignHmacSigner.ComputeSignature(rawBody, TestSecret);

        var webhookRes = await service.ProcessWebhookAsync(rawBody, signature);
        Assert.False(webhookRes.IsDuplicate);
        Assert.Equal(status, webhookRes.SessionStatus);

        // Trạng thái duyệt nội bộ của bảng thanh toán vẫn giữ Approved để có thể thử ký lại
        Assert.Equal("Approved", payments.Payments[paymentId].Status);

        var failedSession = await service.GetSessionByIdAsync(session1.Id);
        Assert.Equal(reason, failedSession.FailureReason);

        // Thử ký lại -> sinh phiên mới AttemptNumber = 2 liên kết PreviousSessionId = session1.Id
        var session2 = await service.RetrySigningAsync(session1.Id, null, Guid.NewGuid());
        Assert.Equal(2, session2.AttemptNumber);
        Assert.Equal(session1.Id, session2.PreviousSessionId);
        Assert.Equal(EsignSessionStatus.Signing, session2.Status);

        var history = await service.GetSessionsByDocumentAsync(paymentId);
        Assert.Equal(2, history.Count);
        Assert.Equal(2, history[0].AttemptNumber);
        Assert.Equal(1, history[1].AttemptNumber);
    }
}
