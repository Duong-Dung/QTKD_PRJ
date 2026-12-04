using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.UnitTests;

public class WorkflowDecisionUnitTests
{
    private sealed class Harness : IAsyncDisposable, IUserDirectoryLookup, IWorkflowAssigneeResolver, IContractStatusSyncService, IWorkflowDecisionUnitOfWork
    {
        public WorkflowDbContext Db { get; } = new(new DbContextOptionsBuilder<WorkflowDbContext>().UseInMemoryDatabase("decisions-" + Guid.NewGuid()).Options);
        public Guid Actor { get; } = Guid.NewGuid();
        public Guid NextActor { get; } = Guid.NewGuid();
        public bool Locked { get; set; }
        public bool MissingActor { get; set; }
        public bool FailResolver { get; set; }
        public WorkflowInstance Instance { get; private set; } = null!;
        public List<WorkflowOutcomeSyncRequest> Outcomes { get; } = [];
        public List<Guid> ResolvedDefinitions { get; } = [];
        public int PendingCountAtResolution { get; private set; }
        public WorkflowDecisionService Service => new(Db, this, this, this, this);
        public WorkflowStepInstance First => Instance.Steps.OrderBy(x => x.StepOrder).First();
        public WorkflowDecisionRequest Request(string? comment = "  Ý kiến xử lý  ") => new() { StepInstanceId = First.Id, Comment = comment };

        public static async Task<Harness> CreateAsync(int count = 3)
        {
            var h = new Harness();
            var definition = new WorkflowDefinition { Code = "DECISION_TEST", Name = "Frozen v1", IsActive = false,
                Steps = Enumerable.Range(1, count).Select(i => new WorkflowStepDefinition { StepOrder = i, Name = "Step " + i,
                    AssigneeType = AssigneeType.User, AssigneeUserId = h.Actor, OnReject = OnRejectAction.RevisionRequested }).ToList() };
            h.Instance = new WorkflowInstance { Definition = definition, EntityType = WorkflowEntityType.Contract, EntityId = Guid.NewGuid(), StartedByUserId = Guid.NewGuid(),
                Steps = definition.Steps.Select(x => new WorkflowStepInstance { StepDefinition = x, StepOrder = x.StepOrder,
                    AssigneeUserId = h.Actor, Status = x.StepOrder == 1 ? WorkflowStepStatus.Pending : WorkflowStepStatus.Waiting }).ToList() };
            h.Db.WorkflowInstances.Add(h.Instance); await h.Db.SaveChangesAsync(); return h;
        }
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default) => operation(ct);
        public Task SyncStatusAsync(WorkflowOutcomeSyncRequest request, CancellationToken ct = default) { Outcomes.Add(request); return Task.CompletedTask; }
        public Task<Dictionary<Guid, int>> LoadPendingCountsAsync(CancellationToken ct = default) => Task.FromResult(new Dictionary<Guid, int> { [Actor] = 1 });
        public Task<Guid> ResolveAssigneeUserIdAsync(WorkflowStepDefinition stepDef, Dictionary<Guid, int>? pendingCounts = null,
            IReadOnlyDictionary<Guid, DirectoryUserSummary>? directUsersById = null, CancellationToken ct = default)
        {
            ResolvedDefinitions.Add(stepDef.Id);
            PendingCountAtResolution = pendingCounts!.GetValueOrDefault(Actor);
            if (FailResolver) throw new UnprocessableEntityException("Không có người duyệt cho bước kế.");
            return Task.FromResult(NextActor);
        }
        public Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
        {
            IReadOnlyDictionary<Guid, DirectoryUserSummary> users = MissingActor ? new Dictionary<Guid, DirectoryUserSummary>()
                : ids.ToDictionary(id => id, id => new DirectoryUserSummary(id, "reviewer", "Reviewer", Guid.NewGuid(), [], !Locked));
            return Task.FromResult(users);
        }
        public Task<IReadOnlyList<DirectoryUserSummary>> GetActiveUsersByRoleAndDepartmentAsync(Guid roleId, Guid departmentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Guid?> ResolveValidActorOrDefaultAsync(Guid? preferredUserId, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    [Fact]
    public async Task ApproveMiddle_UsesTask67AndFrozenVersion_ThenActivatesOnlyNextStep()
    {
        await using var h = await Harness.CreateAsync(); var first = h.First;
        var next = h.Instance.Steps.Single(x => x.StepOrder == 2);
        var result = await h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, h.Request());
        Assert.Equal(WorkflowStepStatus.Approved, first.Status); Assert.Equal(h.Actor, first.ActedByUserId);
        Assert.Equal("Ý kiến xử lý", first.Comment); Assert.NotNull(first.ActedAt);
        Assert.Equal(WorkflowStepStatus.Pending, next.Status); Assert.Equal(h.NextActor, next.AssigneeUserId);
        Assert.Equal(2, h.Instance.CurrentStepOrder); Assert.Equal(WorkflowInstanceStatus.Running, h.Instance.Status);
        Assert.Null(h.Instance.CompletedAt); Assert.Empty(h.Outcomes);
        Assert.Equal(next.StepDefinitionId, Assert.Single(h.ResolvedDefinitions)); Assert.Equal(0, h.PendingCountAtResolution);
        Assert.Equal(next.Id, result.CurrentStepInstanceId); Assert.Equal(h.NextActor, result.CurrentAssigneeUserId);
        var history = await h.Db.WorkflowHistory.SingleAsync();
        Assert.Equal(first.Id, history.StepInstanceId); Assert.Equal("Pending", history.FromStatus); Assert.Equal("Approved", history.ToStatus);
        Assert.Equal(result.HistoryId, history.Id); Assert.Empty(result.CancelledStepInstanceIds);
    }

    [Fact]
    public async Task ApproveLast_CompletesWorkflowAndCallsExistingTask54AdapterOnce()
    {
        await using var h = await Harness.CreateAsync(1);
        var result = await h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, h.Request(null));
        Assert.Equal("Approved", result.WorkflowStatus); Assert.NotNull(result.CompletedAt);
        Assert.Null(result.CurrentStepInstanceId); Assert.Null(result.CurrentAssigneeUserId); Assert.Null(result.CurrentStepOrder);
        Assert.Equal("Approved", Assert.Single(h.Outcomes).Outcome); Assert.Empty(h.ResolvedDefinitions);
    }

    [Theory]
    [InlineData(WorkflowAction.Reject, WorkflowInstanceStatus.Rejected, WorkflowStepStatus.Rejected)]
    [InlineData(WorkflowAction.RequestRevision, WorkflowInstanceStatus.RevisionRequested, WorkflowStepStatus.RevisionRequested)]
    public async Task NegativeActions_AreExplicitAndCancelAllFutureSteps(WorkflowAction action, WorkflowInstanceStatus expected, WorkflowStepStatus step)
    {
        await using var h = await Harness.CreateAsync();
        var result = await h.Service.DecideAsync(h.Instance.Id, h.Actor, action, h.Request("  Cần xử lý  "));
        Assert.Equal(expected, h.Instance.Status); Assert.Equal(step, h.First.Status); Assert.NotNull(h.Instance.CompletedAt);
        Assert.Equal(2, result.CancelledStepInstanceIds.Count);
        Assert.All(h.Instance.Steps.Where(x => x.StepOrder > 1), x =>
        {
            Assert.Equal(WorkflowStepStatus.Cancelled, x.Status); Assert.Null(x.ActedAt); Assert.Null(x.ActedByUserId);
        });
        Assert.Equal(expected.ToString(), Assert.Single(h.Outcomes).Outcome); Assert.Equal("Cần xử lý", h.Outcomes[0].Reason);
        Assert.Equal(3, await h.Db.WorkflowHistory.CountAsync());
        Assert.Equal(2, await h.Db.WorkflowHistory.CountAsync(x => x.Action == WorkflowAction.Cancel));
        Assert.Empty(h.ResolvedDefinitions);
    }

    [Theory]
    [InlineData(WorkflowAction.Reject, null)]
    [InlineData(WorkflowAction.Reject, " ")]
    [InlineData(WorkflowAction.RequestRevision, "")]
    [InlineData(WorkflowAction.RequestRevision, " \t ")]
    public async Task NegativeActionWithoutReason_Returns400WithoutChanges(WorkflowAction action, string? reason)
    {
        await using var h = await Harness.CreateAsync();
        await Assert.ThrowsAsync<ValidationAppException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, action, h.Request(reason)));
        Assert.Equal(WorkflowStepStatus.Pending, h.First.Status); Assert.Empty(h.Outcomes); Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Fact]
    public async Task WrongAssignee_Returns403WithoutChangingAnything()
    {
        await using var h = await Harness.CreateAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => h.Service.DecideAsync(h.Instance.Id, Guid.NewGuid(), WorkflowAction.Approve, h.Request()));
        Assert.Equal(WorkflowStepStatus.Pending, h.First.Status); Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Fact]
    public async Task RepeatingOldStep_CannotAccidentallyApproveNextStepAssignedToSameUser()
    {
        await using var h = await Harness.CreateAsync();
        var request = h.Request();
        await h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, request);
        var next = h.Instance.Steps.Single(x => x.StepOrder == 2); next.AssigneeUserId = h.Actor; await h.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, request));
        Assert.Equal(WorkflowStepStatus.Pending, next.Status); Assert.Equal(1, await h.Db.WorkflowHistory.CountAsync());
    }

    [Fact]
    public async Task FutureStep_CannotBeApprovedOutOfOrder()
    {
        await using var h = await Harness.CreateAsync();
        var request = new WorkflowDecisionRequest { StepInstanceId = h.Instance.Steps.Single(x => x.StepOrder == 2).Id };
        await Assert.ThrowsAsync<ConflictException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, request));
        Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Theory]
    [InlineData(WorkflowInstanceStatus.Approved)]
    [InlineData(WorkflowInstanceStatus.Rejected)]
    [InlineData(WorkflowInstanceStatus.RevisionRequested)]
    [InlineData(WorkflowInstanceStatus.Cancelled)]
    public async Task TerminalInstance_RejectsAnyFurtherDecision(WorkflowInstanceStatus state)
    {
        await using var h = await Harness.CreateAsync(); h.Instance.Status = state; await h.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Reject, h.Request()));
    }

    [Fact]
    public async Task MissingNextAssignee_DoesNotConsumeCurrentStep()
    {
        await using var h = await Harness.CreateAsync(); h.FailResolver = true;
        await Assert.ThrowsAsync<UnprocessableEntityException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, h.Request()));
        Assert.Equal(WorkflowStepStatus.Pending, h.First.Status); Assert.Empty(await h.Db.WorkflowHistory.ToListAsync()); Assert.Empty(h.Outcomes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrLockedUser_Returns403(bool missing)
    {
        await using var h = await Harness.CreateAsync(); h.MissingActor = missing; h.Locked = !missing;
        await Assert.ThrowsAsync<ForbiddenException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, h.Request()));
    }

    [Theory]
    [InlineData("missingStep")]
    [InlineData("emptyStep")]
    [InlineData("longComment")]
    [InlineData("badAction")]
    public async Task MalformedRequest_Returns400(string scenario)
    {
        await using var h = await Harness.CreateAsync(); var request = h.Request();
        if (scenario == "missingStep") request.StepInstanceId = null;
        if (scenario == "emptyStep") request.StepInstanceId = Guid.Empty;
        if (scenario == "longComment") request.Comment = new string('x', 1001);
        await Assert.ThrowsAsync<ValidationAppException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor,
            scenario == "badAction" ? WorkflowAction.Cancel : WorkflowAction.Approve, request));
    }

    [Fact]
    public async Task EmptyActor_Returns401()
    {
        await using var h = await Harness.CreateAsync();
        await Assert.ThrowsAsync<UnauthorizedException>(() => h.Service.DecideAsync(h.Instance.Id, Guid.Empty, WorkflowAction.Approve, h.Request()));
    }

    [Fact]
    public async Task UnknownInstanceOrForeignStep_Returns404()
    {
        await using var h = await Harness.CreateAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => h.Service.DecideAsync(Guid.NewGuid(), h.Actor, WorkflowAction.Approve, h.Request()));
        await Assert.ThrowsAsync<NotFoundException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, new() { StepInstanceId = Guid.NewGuid() }));
    }

    [Theory]
    [InlineData(WorkflowEntityType.PriceList)]
    [InlineData(WorkflowEntityType.PaymentStatement)]
    public async Task MissingBusinessOutcomeAdapter_Returns422WithoutChangingWorkflow(WorkflowEntityType type)
    {
        await using var h = await Harness.CreateAsync(1); h.Instance.EntityType = type; await h.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnprocessableEntityException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, h.Request()));
        Assert.Equal(WorkflowStepStatus.Pending, h.First.Status); Assert.Empty(h.Outcomes); Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Theory]
    [InlineData("missingStep")]
    [InlineData("wrongDefinition")]
    [InlineData("futureAlreadyActed")]
    public async Task InconsistentSteps_CannotBeSkippedOrTreatedAsLast(string scenario)
    {
        await using var h = await Harness.CreateAsync(); var next = h.Instance.Steps.Single(x => x.StepOrder == 2);
        if (scenario == "missingStep") h.Db.WorkflowStepInstances.Remove(next);
        if (scenario == "wrongDefinition") next.StepDefinitionId = Guid.NewGuid();
        if (scenario == "futureAlreadyActed") next.Status = WorkflowStepStatus.Approved;
        await h.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve, h.Request()));
        Assert.Equal(WorkflowStepStatus.Pending, h.First.Status);
    }

    // =========================================================================
    // TASK-58: Bổ sung kiểm thử toàn diện luồng duyệt APR-01..04
    // =========================================================================

    [Theory]
    [InlineData(WorkflowAction.Approve)]
    [InlineData(WorkflowAction.Reject)]
    [InlineData(WorkflowAction.RequestRevision)]
    public async Task APR01_WrongAssignee_ForAllDecisionActions_Returns403WithoutSideEffects(WorkflowAction action)
    {
        await using var h = await Harness.CreateAsync();
        var wrongUser = Guid.NewGuid();
        var request = h.Request("Ý kiến từ người không được giao");

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            h.Service.DecideAsync(h.Instance.Id, wrongUser, action, request));

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, ex.StatusCode);
        Assert.Equal(WorkflowInstanceStatus.Running, h.Instance.Status);
        Assert.Equal(WorkflowStepStatus.Pending, h.First.Status);
        Assert.Null(h.First.ActedAt);
        Assert.Empty(h.Outcomes);
        Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Theory]
    [InlineData(2, WorkflowAction.Approve)]
    [InlineData(2, WorkflowAction.Reject)]
    [InlineData(2, WorkflowAction.RequestRevision)]
    [InlineData(3, WorkflowAction.Approve)]
    [InlineData(3, WorkflowAction.Reject)]
    [InlineData(3, WorkflowAction.RequestRevision)]
    public async Task APR02_SkipToFutureStep_ForAnyAction_ThrowsConflictWithoutChanges(int targetOrder, WorkflowAction action)
    {
        await using var h = await Harness.CreateAsync(3);
        var futureStep = h.Instance.Steps.Single(x => x.StepOrder == targetOrder);
        var request = new WorkflowDecisionRequest { StepInstanceId = futureStep.Id, Comment = "Thử duyệt nhảy bước" };

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            h.Service.DecideAsync(h.Instance.Id, h.Actor, action, request));

        Assert.Equal(System.Net.HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Equal(1, h.Instance.CurrentStepOrder);
        Assert.Equal(WorkflowInstanceStatus.Running, h.Instance.Status);
        Assert.Equal(WorkflowStepStatus.Pending, h.First.Status);
        Assert.Equal(WorkflowStepStatus.Waiting, futureStep.Status);
        Assert.Empty(h.Outcomes);
        Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Theory]
    [InlineData(WorkflowInstanceStatus.Approved, WorkflowAction.Approve)]
    [InlineData(WorkflowInstanceStatus.Approved, WorkflowAction.RequestRevision)]
    [InlineData(WorkflowInstanceStatus.Rejected, WorkflowAction.Approve)]
    [InlineData(WorkflowInstanceStatus.Rejected, WorkflowAction.RequestRevision)]
    [InlineData(WorkflowInstanceStatus.RevisionRequested, WorkflowAction.Approve)]
    [InlineData(WorkflowInstanceStatus.RevisionRequested, WorkflowAction.Reject)]
    public async Task APR02_CompletedOrTerminalInstance_BlocksEveryAction(
        WorkflowInstanceStatus terminalStatus,
        WorkflowAction action)
    {
        await using var h = await Harness.CreateAsync();
        h.Instance.Status = terminalStatus;
        await h.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<ConflictException>(() =>
            h.Service.DecideAsync(h.Instance.Id, h.Actor, action, h.Request("Không hợp lệ")));

        Assert.Empty(h.Outcomes);
        Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Fact]
    public async Task APR02_ApproveThreeStepsSequentially_ReachesApproved_AndBlocksReplay()
    {
        await using var h = await Harness.CreateAsync(3);
        var step1 = h.Instance.Steps.Single(x => x.StepOrder == 1);
        var step2 = h.Instance.Steps.Single(x => x.StepOrder == 2);
        var step3 = h.Instance.Steps.Single(x => x.StepOrder == 3);

        // Bước 1: Actor duyệt -> chuyển bước 2 giao cho NextActor
        var r1 = await h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve,
            new WorkflowDecisionRequest { StepInstanceId = step1.Id, Comment = "KD đạt" });
        Assert.Equal("Running", r1.WorkflowStatus);
        Assert.Equal(2, r1.CurrentStepOrder);
        Assert.Equal(h.NextActor, r1.CurrentAssigneeUserId);
        Assert.Empty(h.Outcomes);

        // Bước 2: NextActor duyệt -> chuyển bước 3 giao cho NextActor
        var r2 = await h.Service.DecideAsync(h.Instance.Id, h.NextActor, WorkflowAction.Approve,
            new WorkflowDecisionRequest { StepInstanceId = step2.Id, Comment = "PC đạt" });
        Assert.Equal("Running", r2.WorkflowStatus);
        Assert.Equal(3, r2.CurrentStepOrder);
        Assert.Equal(h.NextActor, r2.CurrentAssigneeUserId);
        Assert.Empty(h.Outcomes);

        // Bước 3 (cuối): NextActor duyệt -> hoàn tất Approved & đồng bộ trạng thái
        var r3 = await h.Service.DecideAsync(h.Instance.Id, h.NextActor, WorkflowAction.Approve,
            new WorkflowDecisionRequest { StepInstanceId = step3.Id, Comment = "BGD phê duyệt" });
        Assert.Equal("Approved", r3.WorkflowStatus);
        Assert.Null(r3.CurrentStepOrder);
        Assert.Null(r3.CurrentStepInstanceId);
        Assert.Null(r3.CurrentAssigneeUserId);
        Assert.NotNull(r3.CompletedAt);

        Assert.Equal(WorkflowInstanceStatus.Approved, h.Instance.Status);
        Assert.All(h.Instance.Steps, s => Assert.Equal(WorkflowStepStatus.Approved, s.Status));
        Assert.Equal("Approved", Assert.Single(h.Outcomes).Outcome);
        Assert.Equal(3, await h.Db.WorkflowHistory.CountAsync(x => x.Action == WorkflowAction.Approve));

        // Không cho duyệt lại bước cuối sau khi đã hoàn tất (APR-02)
        await Assert.ThrowsAsync<ConflictException>(() =>
            h.Service.DecideAsync(h.Instance.Id, h.NextActor, WorkflowAction.Approve,
                new WorkflowDecisionRequest { StepInstanceId = step3.Id, Comment = "Duyệt lại" }));
    }

    [Theory]
    [InlineData(WorkflowAction.Reject, WorkflowInstanceStatus.Rejected, WorkflowStepStatus.Rejected)]
    [InlineData(WorkflowAction.RequestRevision, WorkflowInstanceStatus.RevisionRequested, WorkflowStepStatus.RevisionRequested)]
    public async Task APR03_APR04_NegativeDecisionAtMiddleStep_PreservesPriorApproved_CancelsFuture_AndSyncsReason(
        WorkflowAction action,
        WorkflowInstanceStatus expectedInstanceStatus,
        WorkflowStepStatus expectedStepStatus)
    {
        await using var h = await Harness.CreateAsync(3);
        var step1 = h.Instance.Steps.Single(x => x.StepOrder == 1);
        var step2 = h.Instance.Steps.Single(x => x.StepOrder == 2);
        var step3 = h.Instance.Steps.Single(x => x.StepOrder == 3);

        await h.Service.DecideAsync(h.Instance.Id, h.Actor, WorkflowAction.Approve,
            new WorkflowDecisionRequest { StepInstanceId = step1.Id, Comment = "Bước 1 đạt" });

        var decision = await h.Service.DecideAsync(h.Instance.Id, h.NextActor, action,
            new WorkflowDecisionRequest { StepInstanceId = step2.Id, Comment = "  Thiếu phụ lục bảng giá  " });

        Assert.Equal(expectedInstanceStatus.ToString(), decision.WorkflowStatus);
        Assert.Equal(WorkflowStepStatus.Approved, step1.Status);
        Assert.Equal(expectedStepStatus, step2.Status);
        Assert.Equal("Thiếu phụ lục bảng giá", step2.Comment);
        Assert.Equal(WorkflowStepStatus.Cancelled, step3.Status);
        Assert.Equal(new[] { step3.Id }, decision.CancelledStepInstanceIds);
        Assert.NotNull(h.Instance.CompletedAt);

        var outcome = Assert.Single(h.Outcomes);
        Assert.Equal(expectedInstanceStatus.ToString(), outcome.Outcome);
        Assert.Equal("Thiếu phụ lục bảng giá", outcome.Reason);
        Assert.Equal(h.NextActor, outcome.ActorUserId);

        // Kiểm tra không cho thao tác tiếp lên bước 2 hoặc bước 3 sau khi đã kết thúc
        await Assert.ThrowsAsync<ConflictException>(() =>
            h.Service.DecideAsync(h.Instance.Id, h.NextActor, WorkflowAction.Approve,
                new WorkflowDecisionRequest { StepInstanceId = step2.Id, Comment = "Thử lại" }));
    }

    [Theory]
    [InlineData(WorkflowAction.Approve, null, WorkflowInstanceStatus.Approved)]
    [InlineData(WorkflowAction.Reject, "Không phù hợp pháp lý", WorkflowInstanceStatus.Rejected)]
    [InlineData(WorkflowAction.RequestRevision, "Bổ sung điều khoản thanh toán", WorkflowInstanceStatus.RevisionRequested)]
    public async Task APR04_AddendumWorkflow_SyncsAllOutcomesViaAdapter(
        WorkflowAction action,
        string? comment,
        WorkflowInstanceStatus expectedStatus)
    {
        await using var h = await Harness.CreateAsync(1);
        h.Instance.EntityType = WorkflowEntityType.Addendum;
        await h.Db.SaveChangesAsync();

        var result = await h.Service.DecideAsync(h.Instance.Id, h.Actor, action, h.Request(comment));

        Assert.Equal(expectedStatus.ToString(), result.WorkflowStatus);
        var synced = Assert.Single(h.Outcomes);
        Assert.Equal("Addendum", synced.EntityType);
        Assert.Equal(h.Instance.EntityId, synced.EntityId);
        Assert.Equal(expectedStatus.ToString(), synced.Outcome);
        Assert.Equal(comment, synced.Reason);
    }
}
