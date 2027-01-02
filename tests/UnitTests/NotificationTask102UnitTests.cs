using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.ESign.DTOs;
using Qtkd.Modules.ESign.Persistence;
using Qtkd.Modules.ESign.Services;
using Qtkd.Modules.Notification.DTOs;
using Qtkd.Modules.Notification.Entities;
using Qtkd.Modules.Notification.Handlers;
using Qtkd.Modules.Notification.Options;
using Qtkd.Modules.Notification.Persistence;
using Qtkd.Modules.Notification.Services;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.UnitTests;

[Trait("Task", "102")]
public sealed class NotificationTask102UnitTests
{
    private sealed class AdjustableClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
        public void AdvanceMinutes(double minutes) => Now = Now.AddMinutes(minutes);
    }

    private sealed class StubUserDirectory(params Guid[] activeUserIds) : IUserDirectoryLookup
    {
        private readonly HashSet<Guid> _users = [.. activeUserIds];

        public Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(
            IEnumerable<Guid> userIds,
            CancellationToken ct = default)
        {
            IReadOnlyDictionary<Guid, DirectoryUserSummary> map = userIds
                .Distinct()
                .Where(_users.Contains)
                .ToDictionary(
                    id => id,
                    id => new DirectoryUserSummary(id, $"user-{id:N}", $"User {id:N}", Guid.Empty, Array.Empty<Guid>(), true));
            return Task.FromResult(map);
        }

        public Task<IReadOnlyList<DirectoryUserSummary>> GetActiveUsersByRoleAndDepartmentAsync(
            Guid roleId,
            Guid departmentId,
            CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DirectoryUserSummary>>(Array.Empty<DirectoryUserSummary>());

        public Task<Guid?> ResolveValidActorOrDefaultAsync(
            Guid? preferredUserId,
            CancellationToken ct = default)
            => Task.FromResult<Guid?>(preferredUserId ?? _users.FirstOrDefault());
    }

    private sealed class PassthroughUnitOfWork : IWorkflowDecisionUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default)
            => operation(ct);
    }

    private sealed class NoOpContractStatusSync : IContractStatusSyncService
    {
        public Task SyncStatusAsync(WorkflowOutcomeSyncRequest request, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class StubDocumentLookup : INotificationDocumentLookup
    {
        public Dictionary<(string EntityType, Guid EntityId), NotificationDocumentContext> Contexts { get; } = new();
        public List<ExpiringContractSnapshot> Contracts { get; } = [];

        public Task<NotificationDocumentContext?> GetDocumentContextAsync(
            string entityType,
            Guid entityId,
            CancellationToken ct = default)
        {
            Contexts.TryGetValue((entityType, entityId), out var ctx);
            return Task.FromResult(ctx);
        }

        public Task<IReadOnlyList<ExpiringContractSnapshot>> GetExpiringContractsAsync(
            DateOnly effectiveDate,
            int maxThresholdDays,
            CancellationToken ct = default)
        {
            var upper = effectiveDate.AddDays(maxThresholdDays);
            IReadOnlyList<ExpiringContractSnapshot> matches = Contracts
                .Where(c => c.EffectiveTo >= effectiveDate && c.EffectiveTo <= upper)
                .ToArray();
            return Task.FromResult(matches);
        }
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class StubPaymentSigningLookup(Guid paymentId, string statementNumber) : IPaymentSigningLookupService
    {
        public Task<PaymentSigningInfoDto?> GetPaymentForSigningAsync(Guid paymentStatementId, CancellationToken ct = default)
            => Task.FromResult(paymentStatementId == paymentId
                ? new PaymentSigningInfoDto(paymentId, statementNumber, Guid.NewGuid(), Guid.NewGuid(), "Approved", 12_000_000m, "hash-payload")
                : null);

        public Task MarkSignedAsync(Guid paymentStatementId, DateTimeOffset signedAt, Guid? actorUserId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private static (NotificationDbContext notifDb, OutboxDbContext outboxDb, WorkflowDbContext wfDb) CreateContexts(string prefix)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var notifDb = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase($"{prefix}_Notif_{suffix}").Options);
        var outboxDb = new OutboxDbContext(new DbContextOptionsBuilder<OutboxDbContext>()
            .UseInMemoryDatabase($"{prefix}_Outbox_{suffix}").Options);
        var wfDb = new WorkflowDbContext(new DbContextOptionsBuilder<WorkflowDbContext>()
            .UseInMemoryDatabase($"{prefix}_Workflow_{suffix}").Options);
        return (notifDb, outboxDb, wfDb);
    }

    private static IOutboxEventHandler[] BuildAllNotificationHandlers(
        INotificationService notifService,
        INotificationDocumentLookup lookup) =>
    [
        new WorkflowStepAssignedNotificationHandler(notifService, lookup),
        new WorkflowApprovedNotificationHandler(notifService, lookup),
        new WorkflowRejectedNotificationHandler(notifService, lookup),
        new WorkflowRevisionRequestedNotificationHandler(notifService, lookup),
        new ESignSignedNotificationHandler(notifService, lookup),
        new ESignFailedNotificationHandler(notifService, lookup),
        new ESignCancelledNotificationHandler(notifService, lookup)
    ];

    [Fact]
    public async Task WorkflowSubmissionAndMultiStepApproval_ThroughOutbox_ShouldNotifyRightRecipientsAtEachStep()
    {
        var (notifDb, outboxDb, wfDb) = CreateContexts("WfMultiStep");
        await using var _1 = notifDb;
        await using var _2 = outboxDb;
        await using var _3 = wfDb;

        var clock = new AdjustableClock(new DateTimeOffset(2026, 4, 10, 9, 0, 0, TimeSpan.Zero));
        var outboxOpts = Options.Create(new OutboxOptions { MaxRetries = 3, BaseRetryDelaySeconds = 5, BatchSize = 20 });
        var publisher = new OutboxPublisher(outboxDb, outboxOpts, clock);

        var submitterId = Guid.CreateVersion7();
        var ownerId = Guid.CreateVersion7();
        var approver1Id = Guid.CreateVersion7();
        var approver2Id = Guid.CreateVersion7();
        var contractId = Guid.CreateVersion7();

        var defId = Guid.CreateVersion7();
        wfDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = defId,
            Code = "WF_CONTRACT_2STEP",
            Name = "Quy trình duyệt HĐ 2 bước",
            EntityType = WorkflowEntityType.Contract,
            Version = 1,
            IsActive = true,
            Steps =
            [
                new WorkflowStepDefinition
                {
                    Id = Guid.CreateVersion7(),
                    DefinitionId = defId,
                    StepOrder = 1,
                    Name = "Trưởng phòng KD duyệt",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = approver1Id
                },
                new WorkflowStepDefinition
                {
                    Id = Guid.CreateVersion7(),
                    DefinitionId = defId,
                    StepOrder = 2,
                    Name = "Ban Giám đốc duyệt",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = approver2Id
                }
            ]
        });
        await wfDb.SaveChangesAsync();

        var users = new StubUserDirectory(submitterId, ownerId, approver1Id, approver2Id);
        var resolver = new WorkflowAssigneeResolver(wfDb, users);
        var submissionService = new WorkflowSubmissionService(wfDb, users, resolver, publisher);
        var decisionService = new WorkflowDecisionService(
            wfDb, users, resolver, new NoOpContractStatusSync(), new PassthroughUnitOfWork(),
            outboxPublisher: publisher);

        var lookup = new StubDocumentLookup();
        lookup.Contexts[("Contract", contractId)] = new NotificationDocumentContext(
            "Contract", contractId, "HD-2026-102", "Hợp đồng vận tải", contractId,
            [ownerId], [ownerId]);

        var notifService = new NotificationService(notifDb, clock);
        var processor = new OutboxProcessor(
            outboxDb, BuildAllNotificationHandlers(notifService, lookup), outboxOpts, clock, NullLogger<OutboxProcessor>.Instance);

        // 1. Gửi trình duyệt -> chỉ approver1 nhận thông báo WorkflowPending
        var submitResult = await submissionService.SubmitAsync(
            new WorkflowSubmissionRequest("Contract", contractId, submitterId, "idem-submit-1", "Trình duyệt HĐ"));
        var p1 = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, p1.ProcessedCount);

        var approver1Notifs = await notifService.GetForUserAsync(approver1Id, new NotificationQuery());
        Assert.Single(approver1Notifs.Items);
        Assert.Equal(NotificationTypes.WorkflowPending, approver1Notifs.Items[0].Type);
        Assert.Equal("Contract", approver1Notifs.Items[0].EntityType);
        Assert.Equal(contractId, approver1Notifs.Items[0].EntityId);
        Assert.Contains("HD-2026-102", approver1Notifs.Items[0].Title);
        Assert.Equal(0, (await notifService.GetUnreadCountAsync(approver2Id)).UnreadCount);

        // 2. Bước 1 phê duyệt -> chuyển bước 2, approver2 nhận thông báo WorkflowPending
        var step1 = await wfDb.WorkflowStepInstances.SingleAsync(s => s.InstanceId == submitResult.WorkflowInstanceId && s.StepOrder == 1);
        var step1Decision = await decisionService.DecideAsync(
            submitResult.WorkflowInstanceId, approver1Id, WorkflowAction.Approve,
            new WorkflowDecisionRequest { StepInstanceId = step1.Id, Comment = "Đồng ý bước 1" });
        var p2 = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, p2.ProcessedCount);

        var approver2Notifs = await notifService.GetForUserAsync(approver2Id, new NotificationQuery());
        Assert.Single(approver2Notifs.Items);
        Assert.Equal(NotificationTypes.WorkflowPending, approver2Notifs.Items[0].Type);
        Assert.Contains("bước 2", approver2Notifs.Items[0].Content);

        // 3. Bước 2 phê duyệt hoàn tất -> submitter & owner cùng nhận WorkflowApproved
        var step2Decision = await decisionService.DecideAsync(
            submitResult.WorkflowInstanceId, approver2Id, WorkflowAction.Approve,
            new WorkflowDecisionRequest { StepInstanceId = step1Decision.CurrentStepInstanceId, Comment = "Duyệt hoàn tất" });
        Assert.Equal("Approved", step2Decision.WorkflowStatus);

        var p3 = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, p3.ProcessedCount);

        var submitterNotifs = await notifService.GetForUserAsync(submitterId, new NotificationQuery());
        var ownerNotifs = await notifService.GetForUserAsync(ownerId, new NotificationQuery());
        Assert.Single(submitterNotifs.Items);
        Assert.Single(ownerNotifs.Items);
        Assert.Equal(NotificationTypes.WorkflowApproved, submitterNotifs.Items[0].Type);
        Assert.Equal(NotificationTypes.WorkflowApproved, ownerNotifs.Items[0].Type);
        Assert.Contains("HD-2026-102", submitterNotifs.Items[0].Title);
    }

    [Fact]
    public async Task WorkflowRejectedAndRevisionRequested_ThroughOutbox_ShouldNotifySubmitterWithReason()
    {
        var (notifDb, outboxDb, wfDb) = CreateContexts("WfRejectRev");
        await using var _1 = notifDb;
        await using var _2 = outboxDb;
        await using var _3 = wfDb;

        var clock = new AdjustableClock(new DateTimeOffset(2026, 4, 10, 10, 0, 0, TimeSpan.Zero));
        var outboxOpts = Options.Create(new OutboxOptions { MaxRetries = 3, BaseRetryDelaySeconds = 5, BatchSize = 20 });
        var publisher = new OutboxPublisher(outboxDb, outboxOpts, clock);

        var submitterId = Guid.CreateVersion7();
        var approverId = Guid.CreateVersion7();
        var contractA = Guid.CreateVersion7();
        var contractB = Guid.CreateVersion7();

        var defId = Guid.CreateVersion7();
        wfDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = defId,
            Code = "WF_CONTRACT_1STEP",
            Name = "Quy trình 1 bước",
            EntityType = WorkflowEntityType.Contract,
            Version = 1,
            IsActive = true,
            Steps =
            [
                new WorkflowStepDefinition
                {
                    Id = Guid.CreateVersion7(),
                    DefinitionId = defId,
                    StepOrder = 1,
                    Name = "Giám đốc duyệt",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = approverId
                }
            ]
        });
        await wfDb.SaveChangesAsync();

        var users = new StubUserDirectory(submitterId, approverId);
        var resolver = new WorkflowAssigneeResolver(wfDb, users);
        var submissionService = new WorkflowSubmissionService(wfDb, users, resolver, publisher);
        var decisionService = new WorkflowDecisionService(
            wfDb, users, resolver, new NoOpContractStatusSync(), new PassthroughUnitOfWork(),
            outboxPublisher: publisher);

        var lookup = new StubDocumentLookup();
        lookup.Contexts[("Contract", contractA)] = new NotificationDocumentContext(
            "Contract", contractA, "HD-REJ-01", "HĐ bị từ chối", contractA, [submitterId], [submitterId]);
        lookup.Contexts[("Contract", contractB)] = new NotificationDocumentContext(
            "Contract", contractB, "HD-REV-02", "HĐ cần sửa", contractB, [submitterId], [submitterId]);

        var notifService = new NotificationService(notifDb, clock);
        var processor = new OutboxProcessor(
            outboxDb, BuildAllNotificationHandlers(notifService, lookup), outboxOpts, clock, NullLogger<OutboxProcessor>.Instance);

        var subA = await submissionService.SubmitAsync(new WorkflowSubmissionRequest("Contract", contractA, submitterId));
        var stepA = await wfDb.WorkflowStepInstances.SingleAsync(s => s.InstanceId == subA.WorkflowInstanceId);
        await decisionService.DecideAsync(
            subA.WorkflowInstanceId, approverId, WorkflowAction.Reject,
            new WorkflowDecisionRequest { StepInstanceId = stepA.Id, Comment = "Sai điều khoản phạt" });

        var subB = await submissionService.SubmitAsync(new WorkflowSubmissionRequest("Contract", contractB, submitterId));
        var stepB = await wfDb.WorkflowStepInstances.SingleAsync(s => s.InstanceId == subB.WorkflowInstanceId);
        await decisionService.DecideAsync(
            subB.WorkflowInstanceId, approverId, WorkflowAction.RequestRevision,
            new WorkflowDecisionRequest { StepInstanceId = stepB.Id, Comment = "Bổ sung phụ lục giá" });

        var summary = await processor.ProcessDueMessagesAsync();
        Assert.Equal(4, summary.ProcessedCount); // 2 StepAssigned + 1 Rejected + 1 RevisionRequested

        var submitterNotifs = await notifService.GetForUserAsync(submitterId, new NotificationQuery());
        Assert.Equal(2, submitterNotifs.TotalCount);
        Assert.Contains(submitterNotifs.Items, n =>
            n.Type == NotificationTypes.WorkflowRejected
            && n.EntityId == contractA
            && n.Content.Contains("Sai điều khoản phạt"));
        Assert.Contains(submitterNotifs.Items, n =>
            n.Type == NotificationTypes.WorkflowRevisionRequested
            && n.EntityId == contractB
            && n.Content.Contains("Bổ sung phụ lục giá"));
    }

    [Fact]
    public async Task ESignSignedWebhook_ThroughOutbox_ShouldNotifyPaymentAndContractOwnersWithoutDuplicatesOnReplay()
    {
        var suffix = Guid.NewGuid().ToString("N");
        await using var esignDb = new ESignDbContext(new DbContextOptionsBuilder<ESignDbContext>()
            .UseInMemoryDatabase($"ESignNotif_ESign_{suffix}").Options);
        await using var outboxDb = new OutboxDbContext(new DbContextOptionsBuilder<OutboxDbContext>()
            .UseInMemoryDatabase($"ESignNotif_Outbox_{suffix}").Options);
        await using var notifDb = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase($"ESignNotif_Notif_{suffix}").Options);

        var clock = new AdjustableClock(new DateTimeOffset(2026, 4, 10, 14, 0, 0, TimeSpan.Zero));
        var outboxOpts = Options.Create(new OutboxOptions { MaxRetries = 3, BaseRetryDelaySeconds = 5, BatchSize = 20 });
        var publisher = new OutboxPublisher(outboxDb, outboxOpts, clock);

        var paymentId = Guid.CreateVersion7();
        var initiatorId = Guid.CreateVersion7();
        var accountantId = Guid.CreateVersion7();
        var salesOwnerId = Guid.CreateVersion7();

        var esignOpts = Options.Create(new ESignOptions());
        var esignService = new ESignService(
            esignDb,
            new StubPaymentSigningLookup(paymentId, "BTT-2026-888"),
            new SimulatedESignProvider(clock),
            esignOpts,
            clock,
            NullLogger<ESignService>.Instance,
            publisher);

        var session = await esignService.SendForSigningAsync(
            new SendESignRequest(paymentId, "PaymentStatement", "Nguyễn Giám Đốc", "gd@qtkd.com"),
            initiatorId);

        var callbackResult = await esignService.SimulateCallbackAsync(
            session.Id,
            new SimulateESignCallbackRequest("Signed", null, "evt-esign-notif-1"),
            initiatorId);
        Assert.False(callbackResult.IsDuplicate);

        var lookup = new StubDocumentLookup();
        lookup.Contexts[("PaymentStatement", paymentId)] = new NotificationDocumentContext(
            "PaymentStatement", paymentId, "BTT-2026-888", "Kỳ 04/2026", Guid.NewGuid(),
            OwnerUserIds: [accountantId, salesOwnerId],
            PaymentOwnerUserIds: [accountantId]);

        var notifService = new NotificationService(notifDb, clock);
        var signedHandler = new ESignSignedNotificationHandler(notifService, lookup);
        var processor = new OutboxProcessor(outboxDb, [signedHandler], outboxOpts, clock, NullLogger<OutboxProcessor>.Instance);

        var summary = await processor.ProcessDueMessagesAsync();
        Assert.Equal(1, summary.ProcessedCount);

        // Cả người gửi ký, kế toán phụ trách và kinh doanh phụ trách đều nhận đúng 1 thông báo ESignSigned
        foreach (var recipient in new[] { initiatorId, accountantId, salesOwnerId })
        {
            var list = await notifService.GetForUserAsync(recipient, new NotificationQuery());
            Assert.Single(list.Items);
            Assert.Equal(NotificationTypes.ESignSigned, list.Items[0].Type);
            Assert.Equal("PaymentStatement", list.Items[0].EntityType);
            Assert.Equal(paymentId, list.Items[0].EntityId);
            Assert.Contains("BTT-2026-888", list.Items[0].Title);
        }

        // Gọi lại handler trực tiếp với cùng OutboxMessage (mô phỏng retry) -> chống trùng hoàn toàn
        var msg = await outboxDb.Messages.AsNoTracking().SingleAsync();
        await signedHandler.HandleAsync(msg);
        Assert.Equal(3, await notifDb.Notifications.CountAsync());
    }

    [Fact]
    public async Task ContractExpiryReminder_ShouldMatchConfiguredThresholdsAndPreventDuplicates()
    {
        await using var notifDb = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase($"ExpiryNotif_{Guid.NewGuid():N}").Options);

        var clock = new AdjustableClock(new DateTimeOffset(2026, 5, 1, 0, 5, 0, TimeSpan.Zero));
        var notifService = new NotificationService(notifDb, clock);

        var owner1 = Guid.CreateVersion7();
        var accountant1 = Guid.CreateVersion7();
        var contractExpiringSoon = Guid.CreateVersion7();
        var contractFarAway = Guid.CreateVersion7();

        var lookup = new StubDocumentLookup();
        lookup.Contracts.Add(new ExpiringContractSnapshot(
            contractExpiringSoon, "HD-EXP-01", "HĐ Kho bãi 2026", "Công ty Biển Đông",
            new DateOnly(2026, 5, 26), owner1, accountant1, owner1)); // còn 25 ngày từ 2026-05-01 -> khớp mốc 30 ngày
        lookup.Contracts.Add(new ExpiringContractSnapshot(
            contractFarAway, "HD-FAR-02", "HĐ Dài hạn", "Công ty Sao Mai",
            new DateOnly(2026, 7, 15), owner1, null, owner1)); // còn 75 ngày -> không nhắc

        var optionsMonitor = new StaticOptionsMonitor<ContractExpiryReminderOptions>(new ContractExpiryReminderOptions
        {
            Enabled = true,
            ThresholdDays = [30, 7, 1]
        });

        var reminderService = new ContractExpiryReminderService(lookup, notifService, optionsMonitor);

        // Chạy lần 1 ngày 2026-05-01 -> tạo 2 thông báo (owner1 + accountant1) cho mốc 30 ngày
        var createdRun1 = await reminderService.ProcessExpiringContractsAsync(new DateOnly(2026, 5, 1));
        Assert.Equal(2, createdRun1);

        // Chạy lặp lại trong cùng ngày 2026-05-01 -> chống trùng, 0 bản ghi mới
        var createdSameDay = await reminderService.ProcessExpiringContractsAsync(new DateOnly(2026, 5, 1));
        Assert.Equal(0, createdSameDay);

        // Chạy ngày hôm sau 2026-05-02 (còn 24 ngày, vẫn thuộc mốc 30 ngày) -> chống trùng, 0 bản ghi mới
        var createdNextDaySameBucket = await reminderService.ProcessExpiringContractsAsync(new DateOnly(2026, 5, 2));
        Assert.Equal(0, createdNextDaySameBucket);

        // Tới ngày 2026-05-19 (còn 7 ngày -> bước sang mốc 7 ngày) -> tạo thêm 2 thông báo mới
        var createdMilestone7 = await reminderService.ProcessExpiringContractsAsync(new DateOnly(2026, 5, 19));
        Assert.Equal(2, createdMilestone7);

        // Chạy lại mốc 7 ngày vào ngày 2026-05-20 (còn 6 ngày, vẫn mốc 7 ngày) -> 0 bản ghi mới
        var createdMilestone7Replay = await reminderService.ProcessExpiringContractsAsync(new DateOnly(2026, 5, 20));
        Assert.Equal(0, createdMilestone7Replay);

        var ownerList = await notifService.GetForUserAsync(owner1, new NotificationQuery());
        Assert.Equal(2, ownerList.TotalCount);
        Assert.All(ownerList.Items, item =>
        {
            Assert.Equal(NotificationTypes.ContractExpiring, item.Type);
            Assert.Equal("Contract", item.EntityType);
            Assert.Equal(contractExpiringSoon, item.EntityId);
        });
    }

    [Fact]
    public async Task NotificationService_PaginationUnreadCountAndOwnershipGuard_ShouldWorkCorrectly()
    {
        await using var notifDb = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase($"NotifApiLogic_{Guid.NewGuid():N}").Options);

        var clock = new AdjustableClock(new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero));
        var notifService = new NotificationService(notifDb, clock);

        var userA = Guid.CreateVersion7();
        var userB = Guid.CreateVersion7();

        await notifService.CreateBatchAsync(
        [
            new CreateNotificationRequest(userA, "TB 1", "Nội dung 1", NotificationTypes.WorkflowPending),
            new CreateNotificationRequest(userA, "TB 2", "Nội dung 2", NotificationTypes.ContractExpiring),
            new CreateNotificationRequest(userA, "TB 3", "Nội dung 3", NotificationTypes.ESignSigned),
            new CreateNotificationRequest(userB, "TB User B", "Nội dung B", NotificationTypes.WorkflowApproved)
        ]);

        // Phân trang pageSize=2
        var page1 = await notifService.GetForUserAsync(userA, new NotificationQuery { PageIndex = 1, PageSize = 2 });
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.TotalPages);
        Assert.True(page1.HasNextPage);
        Assert.Equal(3, page1.UnreadCount);

        // User B không được đánh dấu đã đọc thông báo của User A
        var targetId = page1.Items[0].Id;
        await Assert.ThrowsAsync<ForbiddenException>(() => notifService.MarkAsReadAsync(userB, targetId));

        // User A đánh dấu đã đọc 1 thông báo
        var marked = await notifService.MarkAsReadAsync(userA, targetId);
        Assert.True(marked.Notification.IsRead);
        Assert.NotNull(marked.Notification.ReadAt);
        Assert.Equal(2, marked.UnreadCount);

        // Lọc unreadOnly=true chỉ còn 2 bản ghi
        var unreadOnly = await notifService.GetForUserAsync(userA, new NotificationQuery { UnreadOnly = true });
        Assert.Equal(2, unreadOnly.TotalCount);
        Assert.All(unreadOnly.Items, i => Assert.False(i.IsRead));

        // Đánh dấu đã đọc tất cả của User A -> User B không bị ảnh hưởng
        var markAll = await notifService.MarkAllAsReadAsync(userA);
        Assert.Equal(2, markAll.MarkedCount);
        Assert.Equal(0, markAll.UnreadCount);
        Assert.Equal(1, (await notifService.GetUnreadCountAsync(userB)).UnreadCount);
    }

    [Fact]
    public async Task ESignFailedAndCancelled_ThroughOutbox_ShouldNotifyAccountantWithReason()
    {
        var suffix = Guid.NewGuid().ToString("N");
        await using var outboxDb = new OutboxDbContext(new DbContextOptionsBuilder<OutboxDbContext>()
            .UseInMemoryDatabase($"ESignFailCancel_Outbox_{suffix}").Options);
        await using var notifDb = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase($"ESignFailCancel_Notif_{suffix}").Options);

        var clock = new AdjustableClock(new DateTimeOffset(2026, 4, 15, 11, 0, 0, TimeSpan.Zero));
        var outboxOpts = Options.Create(new OutboxOptions { MaxRetries = 3, BaseRetryDelaySeconds = 5, BatchSize = 20 });
        var publisher = new OutboxPublisher(outboxDb, outboxOpts, clock);

        var paymentId = Guid.CreateVersion7();
        var initiatorId = Guid.CreateVersion7();
        var accountantId = Guid.CreateVersion7();

        var lookup = new StubDocumentLookup();
        lookup.Contexts[("PaymentStatement", paymentId)] = new NotificationDocumentContext(
            "PaymentStatement", paymentId, "BTT-2026-999", "Kỳ 04/2026", Guid.NewGuid(),
            OwnerUserIds: [accountantId],
            PaymentOwnerUserIds: [accountantId]);

        await publisher.EnqueueAsync(
            OutboxEventTypes.ESignSessionFailed,
            new
            {
                sessionId = Guid.CreateVersion7(),
                documentId = paymentId,
                documentType = "PaymentStatement",
                documentCode = "BTT-2026-999",
                status = "Failed",
                reason = "HSM timeout",
                initiatedByUserId = initiatorId
            },
            aggregateId: paymentId,
            idempotencyKey: "esign-fail-test-1");

        await publisher.EnqueueAsync(
            OutboxEventTypes.ESignSessionCancelled,
            new
            {
                sessionId = Guid.CreateVersion7(),
                documentId = paymentId,
                documentType = "PaymentStatement",
                documentCode = "BTT-2026-999",
                status = "Cancelled",
                reason = "Người ký hủy phiên",
                initiatedByUserId = initiatorId
            },
            aggregateId: paymentId,
            idempotencyKey: "esign-cancel-test-1");

        var notifService = new NotificationService(notifDb, clock);
        var processor = new OutboxProcessor(
            outboxDb,
            BuildAllNotificationHandlers(notifService, lookup),
            outboxOpts,
            clock,
            NullLogger<OutboxProcessor>.Instance);

        var summary = await processor.ProcessDueMessagesAsync();
        Assert.Equal(2, summary.ProcessedCount);

        var accountantNotifs = await notifService.GetForUserAsync(accountantId, new NotificationQuery());
        Assert.Equal(2, accountantNotifs.TotalCount);
        Assert.Contains(accountantNotifs.Items, n => n.Type == NotificationTypes.ESignFailed && n.Content.Contains("HSM timeout"));
        Assert.Contains(accountantNotifs.Items, n => n.Type == NotificationTypes.ESignCancelled && n.Content.Contains("Người ký hủy phiên"));
    }

    [Fact]
    public void NotificationDbContext_ShouldConfigureSchemaTableAndUniqueDeduplicationIndex()
    {
        using var db = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase($"NotifSchema_{Guid.NewGuid():N}").Options);

        var entityType = db.Model.FindEntityType(typeof(NotificationMessage));
        Assert.NotNull(entityType);
        Assert.Equal("notifications", entityType!.GetDefaultSchema());
        Assert.Equal("notifications", entityType.GetTableName());

        var dedupIndex = entityType.GetIndexes()
            .SingleOrDefault(ix => ix.GetDatabaseName() == "uq_notifications_deduplication_key");
        Assert.NotNull(dedupIndex);
        Assert.True(dedupIndex!.IsUnique);
        Assert.Equal("deduplication_key IS NOT NULL", dedupIndex.GetFilter());
    }
}
