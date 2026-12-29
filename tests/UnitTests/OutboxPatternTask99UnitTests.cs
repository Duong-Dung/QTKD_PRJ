using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.Modules.ESign.DTOs;
using Qtkd.Modules.ESign.Entities;
using Qtkd.Modules.ESign.Persistence;
using Qtkd.Modules.ESign.Services;

namespace Qtkd.UnitTests;

[Trait("Task", "99")]
public sealed class OutboxPatternTask99UnitTests
{
    private sealed class AdjustableClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
        public void AdvanceSeconds(double seconds) => Now = Now.AddSeconds(seconds);
    }

    private sealed class FlakyOutboxHandler(int failTimesBeforeSuccess) : IOutboxEventHandler
    {
        private int _attempts;
        public string EventType => "Test.FlakyEvent";
        public int Attempts => _attempts;
        public List<Guid> ProcessedMessageIds { get; } = [];

        public Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
        {
            _attempts++;
            if (_attempts <= failTimesBeforeSuccess)
            {
                throw new InvalidOperationException($"Dịch vụ đích tạm lỗi lần #{_attempts}");
            }

            ProcessedMessageIds.Add(message.Id);
            return Task.CompletedTask;
        }
    }

    private sealed class StubPaymentLookup(Guid paymentId) : IPaymentSigningLookupService
    {
        public Task<PaymentSigningInfoDto?> GetPaymentForSigningAsync(Guid paymentStatementId, CancellationToken ct = default)
            => Task.FromResult(paymentStatementId == paymentId
                ? new PaymentSigningInfoDto(paymentId, "BTT-OUTBOX-01", Guid.NewGuid(), Guid.NewGuid(), "Approved", 5_000_000m, "hash-src")
                : null);

        public Task MarkSignedAsync(Guid paymentStatementId, DateTimeOffset signedAt, Guid? actorUserId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task EnqueueAsync_WithSameIdempotencyKey_ShouldNotCreateDuplicateMessages()
    {
        await using var outboxDb = new OutboxDbContext(new DbContextOptionsBuilder<OutboxDbContext>()
            .UseInMemoryDatabase($"OutboxIdem_{Guid.NewGuid()}").Options);
        var clock = new AdjustableClock(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        var opts = Options.Create(new OutboxOptions { MaxRetries = 3, BaseRetryDelaySeconds = 10 });
        var publisher = new OutboxPublisher(outboxDb, opts, clock);

        var m1 = await publisher.EnqueueAsync("Test.FlakyEvent", new { x = 1 }, idempotencyKey: "key-unique-1");
        var m2 = await publisher.EnqueueAsync("Test.FlakyEvent", new { x = 1 }, idempotencyKey: "key-unique-1");

        Assert.Equal(m1.Id, m2.Id);
        Assert.Equal(1, await outboxDb.Messages.CountAsync());
    }

    [Fact]
    public async Task OutboxProcessor_TransientFailures_ShouldRetryWithExponentialBackoffAndDeadLetterWhenExhausted()
    {
        await using var outboxDb = new OutboxDbContext(new DbContextOptionsBuilder<OutboxDbContext>()
            .UseInMemoryDatabase($"OutboxBackoff_{Guid.NewGuid()}").Options);
        var clock = new AdjustableClock(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        var opts = Options.Create(new OutboxOptions { MaxRetries = 3, BaseRetryDelaySeconds = 10, BatchSize = 10 });
        var publisher = new OutboxPublisher(outboxDb, opts, clock);
        var alwaysFailingHandler = new FlakyOutboxHandler(failTimesBeforeSuccess: 10);
        var processor = new OutboxProcessor(outboxDb, [alwaysFailingHandler], opts, clock, NullLogger<OutboxProcessor>.Instance);

        var msg = await publisher.EnqueueAsync("Test.FlakyEvent", new { demo = "backoff" });

        // Lần 1: lỗi -> RetryCount = 1, backoff = 10s
        var r1 = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, r1.RetriedCount);
        var state1 = await outboxDb.Messages.AsNoTracking().SingleAsync(m => m.Id == msg.Id);
        Assert.Equal(OutboxMessageStatus.Failed, state1.Status);
        Assert.Equal(1, state1.RetryCount);
        Assert.Equal(clock.Now.AddSeconds(10), state1.NextRetryAt);

        // Chưa tới hạn backoff (5s) -> worker KHÔNG chạy lại
        clock.AdvanceSeconds(5);
        var rEarly = await processor.ProcessDueMessagesAsync();
        Assert.Equal(0, rEarly.PickedCount);

        // Đủ 10s -> Lần 2: lỗi -> RetryCount = 2, backoff = 20s (10 * 2^1)
        clock.AdvanceSeconds(5);
        var r2 = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, r2.RetriedCount);
        var state2 = await outboxDb.Messages.AsNoTracking().SingleAsync(m => m.Id == msg.Id);
        Assert.Equal(2, state2.RetryCount);
        Assert.Equal(clock.Now.AddSeconds(20), state2.NextRetryAt);

        // Đủ 20s -> Lần 3: vượt MaxRetries = 3 -> DeadLettered
        clock.AdvanceSeconds(20);
        var r3 = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, r3.DeadLetteredCount);
        var state3 = await outboxDb.Messages.AsNoTracking().SingleAsync(m => m.Id == msg.Id);
        Assert.Equal(OutboxMessageStatus.DeadLettered, state3.Status);
        Assert.Equal(3, state3.RetryCount);
        Assert.Null(state3.NextRetryAt);
    }

    [Fact]
    public async Task OutageRecovery_WhenESignProviderIsDownThenRestored_ShouldProcessExactlyOnceWithNoLossOrDuplicate()
    {
        var suffix = Guid.NewGuid().ToString("N");
        await using var esignDb = new ESignDbContext(new DbContextOptionsBuilder<ESignDbContext>()
            .UseInMemoryDatabase($"OutboxESignRecovery_{suffix}").Options);
        await using var outboxDb = new OutboxDbContext(new DbContextOptionsBuilder<OutboxDbContext>()
            .UseInMemoryDatabase($"OutboxRecovery_{suffix}").Options);

        var clock = new AdjustableClock(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        var paymentId = Guid.NewGuid();
        var provider = new SimulatedESignProvider(clock) { IsTemporarilyUnavailable = true }; // Tắt dịch vụ ký
        var esignOpts = Options.Create(new ESignOptions());
        var outboxOpts = Options.Create(new OutboxOptions { MaxRetries = 5, BaseRetryDelaySeconds = 10, BatchSize = 20 });
        var publisher = new OutboxPublisher(outboxDb, outboxOpts, clock);

        var esignService = new ESignService(
            esignDb,
            new StubPaymentLookup(paymentId),
            provider,
            esignOpts,
            clock,
            NullLogger<ESignService>.Instance,
            publisher);

        var handler = new ESignDispatchOutboxHandler(esignService);
        var processor = new OutboxProcessor(outboxDb, [handler], outboxOpts, clock, NullLogger<OutboxProcessor>.Instance);

        // 1. Gửi ký trong lúc dịch vụ ký đang tắt -> phiên ký lưu Pending, sự kiện đẩy vào Outbox
        var created = await esignService.SendForSigningAsync(
            new SendESignRequest(paymentId, "PaymentStatement", "Trần Giám Đốc", "director@qtkd.com"),
            Guid.NewGuid());
        Assert.Equal(EsignSessionStatus.Pending, created.Status);
        Assert.Null(created.ProviderSessionId);

        // 2. Worker chạy khi dịch vụ vẫn đang tắt -> thử lại thất bại, hẹn backoff 10s, không mất sự kiện
        var duringOutage = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, duringOutage.RetriedCount);
        Assert.Equal(0, duringOutage.ProcessedCount);

        // 3. Bật lại dịch vụ ký & đến thời điểm retry -> sự kiện được xử lý thành công, phiên ký tự chuyển Signing
        provider.IsTemporarilyUnavailable = false;
        clock.AdvanceSeconds(15);

        var afterRecovery = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, afterRecovery.ProcessedCount);
        Assert.Equal(0, afterRecovery.RetriedCount);

        var sessionAfter = await esignService.GetSessionByIdAsync(created.Id);
        Assert.Equal(EsignSessionStatus.Signing, sessionAfter.Status);
        Assert.False(string.IsNullOrWhiteSpace(sessionAfter.ProviderSessionId));

        // 4. Worker chạy tiếp lần nữa -> KHÔNG xử lý trùng
        clock.AdvanceSeconds(60);
        var subsequentRun = await processor.ProcessDueMessagesAsync();
        Assert.Equal(0, subsequentRun.PickedCount);

        var outboxMsg = await outboxDb.Messages.AsNoTracking().SingleAsync();
        Assert.Equal(OutboxMessageStatus.Processed, outboxMsg.Status);
        Assert.Equal(1, outboxMsg.RetryCount);
        Assert.NotNull(outboxMsg.ProcessedAt);
    }
}
