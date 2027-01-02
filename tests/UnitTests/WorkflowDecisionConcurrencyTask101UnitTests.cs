using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.Authorization;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.UnitTests;

/// <summary>
/// TASK-101 (PB-33): Kiểm thử đơn vị cơ chế chống duyệt đồng thời (Race Condition),
/// optimistic concurrency (xmin/RowVersion), ánh xạ ngoại lệ khóa/xung đột sang 409 Conflict
/// và phân quyền ngữ cảnh cho request duyệt trùng khi bước đã chuyển sang người duyệt kế tiếp.
/// </summary>
[Trait("Task", "101")]
public class WorkflowDecisionConcurrencyTask101UnitTests
{
    private sealed class ConcurrencyHarness : IAsyncDisposable, IUserDirectoryLookup, IWorkflowAssigneeResolver, IContractStatusSyncService, IWorkflowDecisionUnitOfWork
    {
        private readonly string _dbName = "task101-concurrency-" + Guid.NewGuid();
        private readonly SemaphoreSlim _gate = new(1, 1);

        public DbContextOptions<WorkflowDbContext> Options { get; }
        public WorkflowDbContext Db { get; }
        public Guid Actor { get; } = Guid.NewGuid();
        public Guid NextActor { get; } = Guid.NewGuid();
        public WorkflowInstance Instance { get; private set; } = null!;
        public List<WorkflowOutcomeSyncRequest> Outcomes { get; } = [];
        public Func<CancellationToken, Task>? FaultBeforeCommit { get; set; }
        public bool FailFastOnLockContention { get; set; }

        public ConcurrencyHarness()
        {
            Options = new DbContextOptionsBuilder<WorkflowDbContext>()
                .UseInMemoryDatabase(_dbName)
                .Options;
            Db = new WorkflowDbContext(Options);
        }

        public WorkflowDecisionService CreateService(WorkflowDbContext? context = null) =>
            new(context ?? Db, this, this, this, this);

        public WorkflowStepInstance FirstStep => Instance.Steps.OrderBy(x => x.StepOrder).First();

        public static async Task<ConcurrencyHarness> CreateAsync(int stepCount = 2, uint initialRowVersion = 42)
        {
            var h = new ConcurrencyHarness();
            var definition = new WorkflowDefinition
            {
                Code = "TASK101_DEF",
                Name = "Quy trình kiểm thử TASK-101",
                IsActive = true,
                Steps = Enumerable.Range(1, stepCount).Select(i => new WorkflowStepDefinition
                {
                    StepOrder = i,
                    Name = $"Bước {i}",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = i == 1 ? h.Actor : h.NextActor,
                    OnReject = OnRejectAction.RevisionRequested
                }).ToList()
            };

            h.Instance = new WorkflowInstance
            {
                Definition = definition,
                EntityType = WorkflowEntityType.Contract,
                EntityId = Guid.NewGuid(),
                StartedByUserId = Guid.NewGuid(),
                RowVersion = initialRowVersion,
                Steps = definition.Steps.Select(step => new WorkflowStepInstance
                {
                    StepDefinition = step,
                    StepOrder = step.StepOrder,
                    AssigneeUserId = step.StepOrder == 1 ? h.Actor : h.NextActor,
                    Status = step.StepOrder == 1 ? WorkflowStepStatus.Pending : WorkflowStepStatus.Waiting,
                    RowVersion = initialRowVersion
                }).ToList()
            };

            h.Db.WorkflowInstances.Add(h.Instance);
            await h.Db.SaveChangesAsync();
            return h;
        }

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default)
        {
            if (FailFastOnLockContention)
            {
                if (!await _gate.WaitAsync(0, ct))
                {
                    throw CreatePostgresException(PostgresErrorCodes.LockNotAvailable, "could not obtain lock on row in relation \"workflow_instances\"");
                }
            }
            else
            {
                await _gate.WaitAsync(ct);
            }

            try
            {
                if (FaultBeforeCommit != null)
                {
                    await FaultBeforeCommit(ct);
                }

                return await operation(ct);
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task SyncStatusAsync(WorkflowOutcomeSyncRequest request, CancellationToken ct = default)
        {
            lock (Outcomes)
            {
                Outcomes.Add(request);
            }

            return Task.CompletedTask;
        }

        public Task<Dictionary<Guid, int>> LoadPendingCountsAsync(CancellationToken ct = default) =>
            Task.FromResult(new Dictionary<Guid, int> { [Actor] = 1 });

        public Task<Guid> ResolveAssigneeUserIdAsync(
            WorkflowStepDefinition stepDef,
            Dictionary<Guid, int>? pendingCounts = null,
            IReadOnlyDictionary<Guid, DirectoryUserSummary>? directUsersById = null,
            CancellationToken ct = default) =>
            Task.FromResult(NextActor);

        public Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(
            IEnumerable<Guid> ids,
            CancellationToken ct = default)
        {
            IReadOnlyDictionary<Guid, DirectoryUserSummary> users = ids.ToDictionary(
                id => id,
                id => new DirectoryUserSummary(id, "reviewer", "Người duyệt", Guid.NewGuid(), [], true));
            return Task.FromResult(users);
        }

        public Task<IReadOnlyList<DirectoryUserSummary>> GetActiveUsersByRoleAndDepartmentAsync(Guid roleId, Guid departmentId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Guid?> ResolveValidActorOrDefaultAsync(Guid? preferredUserId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            _gate.Dispose();
            return Db.DisposeAsync();
        }
    }

    private static PostgresException CreatePostgresException(string sqlState, string message) =>
        new(message, "ERROR", "ERROR", sqlState);

    [Fact]
    public async Task ExpectedRowVersion_Mismatch_Throws409ConflictWithoutMutatingStepOrHistory()
    {
        await using var h = await ConcurrencyHarness.CreateAsync(stepCount: 2, initialRowVersion: 100);
        var step = h.FirstStep;

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            h.CreateService().DecideAsync(
                h.Instance.Id,
                h.Actor,
                WorkflowAction.Approve,
                new WorkflowDecisionRequest
                {
                    StepInstanceId = step.Id,
                    Comment = "Duyệt với RowVersion cũ",
                    ExpectedRowVersion = 99
                }));

        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Contains("RowVersion/xmin", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WorkflowStepStatus.Pending, step.Status);
        Assert.Equal(1, h.Instance.CurrentStepOrder);
        Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
        Assert.Empty(h.Outcomes);
    }

    [Fact]
    public async Task ExpectedRowVersion_Matching_SucceedsNormally()
    {
        await using var h = await ConcurrencyHarness.CreateAsync(stepCount: 2, initialRowVersion: 100);
        var step = h.FirstStep;

        var result = await h.CreateService().DecideAsync(
            h.Instance.Id,
            h.Actor,
            WorkflowAction.Approve,
            new WorkflowDecisionRequest
            {
                StepInstanceId = step.Id,
                Comment = "Khớp phiên bản",
                ExpectedRowVersion = 100
            });

        Assert.Equal("Approved", result.StepStatus);
        Assert.Equal(2, result.CurrentStepOrder);
        Assert.Single(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Fact]
    public async Task DbUpdateConcurrencyException_IsMappedTo409ConflictWithClearMessage()
    {
        await using var h = await ConcurrencyHarness.CreateAsync();
        h.FaultBeforeCommit = _ => throw new DbUpdateConcurrencyException("Simulated xmin mismatch");

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            h.CreateService().DecideAsync(
                h.Instance.Id,
                h.Actor,
                WorkflowAction.Approve,
                new WorkflowDecisionRequest { StepInstanceId = h.FirstStep.Id, Comment = "Duyệt" }));

        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Contains("xung đột phiên bản", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WorkflowStepStatus.Pending, h.FirstStep.Status);
        Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Theory]
    [InlineData(PostgresErrorCodes.LockNotAvailable, false, "đang được xử lý đồng thời")]
    [InlineData(PostgresErrorCodes.DeadlockDetected, false, "Xung đột xử lý đồng thời")]
    [InlineData(PostgresErrorCodes.SerializationFailure, false, "Xung đột xử lý đồng thời")]
    [InlineData(PostgresErrorCodes.UniqueViolation, true, "thay đổi đồng thời")]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, true, "thay đổi đồng thời")]
    public async Task PostgresLockAndConcurrencyErrors_AreMappedTo409Conflict(
        string sqlState,
        bool wrapInDbUpdateException,
        string expectedMessageFragment)
    {
        await using var h = await ConcurrencyHarness.CreateAsync();
        h.FaultBeforeCommit = _ =>
        {
            Exception pg = CreatePostgresException(sqlState, $"Simulated PostgreSQL {sqlState}");
            throw wrapInDbUpdateException ? new DbUpdateException("Simulated EF wrapper", pg) : pg;
        };

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            h.CreateService().DecideAsync(
                h.Instance.Id,
                h.Actor,
                WorkflowAction.Approve,
                new WorkflowDecisionRequest { StepInstanceId = h.FirstStep.Id, Comment = "Duyệt" }));

        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Contains(expectedMessageFragment, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WorkflowStepStatus.Pending, h.FirstStep.Status);
        Assert.Empty(await h.Db.WorkflowHistory.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParallelBarrierCalls_OnSameStep_AllowExactlyOneSuccessAndOneConflict(bool failFastOnLockContention)
    {
        await using var h = await ConcurrencyHarness.CreateAsync(stepCount: 2);
        h.FailFastOnLockContention = failFastOnLockContention;
        var instanceId = h.Instance.Id;
        var stepId = h.FirstStep.Id;
        using var barrier = new Barrier(2);

        async Task<(bool Succeeded, ConflictException? Conflict)> ExecuteParallelAsync(string comment)
        {
            await using var isolatedDb = new WorkflowDbContext(h.Options);
            var service = h.CreateService(isolatedDb);
            barrier.SignalAndWait(TimeSpan.FromSeconds(5));
            try
            {
                await service.DecideAsync(instanceId, h.Actor, WorkflowAction.Approve,
                    new WorkflowDecisionRequest { StepInstanceId = stepId, Comment = comment });
                return (true, null);
            }
            catch (ConflictException ex)
            {
                return (false, ex);
            }
        }

        var results = await Task.WhenAll(
            Task.Run(() => ExecuteParallelAsync("Luồng 1")),
            Task.Run(() => ExecuteParallelAsync("Luồng 2")));

        Assert.Single(results, r => r.Succeeded);
        var failed = Assert.Single(results, r => !r.Succeeded);
        Assert.NotNull(failed.Conflict);
        Assert.Equal(HttpStatusCode.Conflict, failed.Conflict!.StatusCode);

        await using var verifyDb = new WorkflowDbContext(h.Options);
        var verifyInstance = await verifyDb.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == instanceId);
        Assert.Equal(WorkflowInstanceStatus.Running, verifyInstance.Status);
        Assert.Equal(2, verifyInstance.CurrentStepOrder);
        Assert.Equal(WorkflowStepStatus.Approved, verifyInstance.Steps.Single(x => x.StepOrder == 1).Status);
        Assert.Equal(WorkflowStepStatus.Pending, verifyInstance.Steps.Single(x => x.StepOrder == 2).Status);
        Assert.Equal(1, await verifyDb.WorkflowHistory.CountAsync(x => x.InstanceId == instanceId));
    }

    [Fact]
    public async Task WorkflowStepAssigneeHandler_ConcurrentReplayOfCompletedStep_AllowsDecisionServiceToReturn409InsteadOf403()
    {
        var options = new DbContextOptionsBuilder<WorkflowDbContext>()
            .UseInMemoryDatabase("task101-auth-" + Guid.NewGuid())
            .Options;
        await using var wfDb = new WorkflowDbContext(options);

        var managerA = Guid.NewGuid();
        var managerB = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var step1Id = Guid.NewGuid();
        var step2Id = Guid.NewGuid();

        // Trạng thái ngay sau khi request 1 của managerA vừa duyệt xong bước 1 và bước 2 đã chuyển sang managerB
        wfDb.WorkflowInstances.Add(new WorkflowInstance
        {
            Id = instanceId,
            DefinitionId = Guid.NewGuid(),
            EntityType = WorkflowEntityType.Contract,
            EntityId = Guid.NewGuid(),
            Status = WorkflowInstanceStatus.Running,
            CurrentStepOrder = 2,
            StartedByUserId = Guid.NewGuid(),
            Steps =
            {
                new WorkflowStepInstance
                {
                    Id = step1Id,
                    InstanceId = instanceId,
                    StepDefinitionId = Guid.NewGuid(),
                    StepOrder = 1,
                    AssigneeUserId = managerA,
                    Status = WorkflowStepStatus.Approved,
                    ActedByUserId = managerA,
                    ActedAt = DateTimeOffset.UtcNow
                },
                new WorkflowStepInstance
                {
                    Id = step2Id,
                    InstanceId = instanceId,
                    StepDefinitionId = Guid.NewGuid(),
                    StepOrder = 2,
                    AssigneeUserId = managerB,
                    Status = WorkflowStepStatus.Pending
                }
            }
        });
        await wfDb.SaveChangesAsync();

        var handler = new WorkflowStepAssigneeHandler(wfDb);
        var requirement = new WorkflowStepAssigneeRequirement();
        var principalA = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, managerA.ToString()),
            new Claim(ClaimTypes.Role, "MANAGER")
        ], "TestAuth"));

        // 1. Request song song thứ 2 của managerA vẫn nhắm tới step1Id -> đi qua auth để WorkflowDecisionService trả 409 Conflict
        var replayHttpContext = CreateJsonPostContext(instanceId, step1Id);
        var replayAuthContext = new AuthorizationHandlerContext([requirement], principalA, replayHttpContext);
        await handler.HandleAsync(replayAuthContext);
        Assert.True(replayAuthContext.HasSucceeded);
        Assert.False(replayAuthContext.HasFailed);
        Assert.Equal(0, replayHttpContext.Request.Body.Position); // Body được tua lại nguyên vẹn cho model binding

        // 2. Nếu managerA cố tình duyệt bước 2 (đang giao cho managerB) -> vẫn bị chặn 403 Forbidden (APR-01)
        var step2HttpContext = CreateJsonPostContext(instanceId, step2Id);
        var step2AuthContext = new AuthorizationHandlerContext([requirement], principalA, step2HttpContext);
        await handler.HandleAsync(step2AuthContext);
        Assert.False(step2AuthContext.HasSucceeded);
        Assert.True(step2AuthContext.HasFailed);
    }

    private static DefaultHttpContext CreateJsonPostContext(Guid instanceId, Guid stepInstanceId)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Post;
        httpContext.Request.ContentType = "application/json";
        httpContext.Request.RouteValues["id"] = instanceId.ToString();
        var payload = Encoding.UTF8.GetBytes($"{{\"stepInstanceId\":\"{stepInstanceId}\",\"comment\":\"Duyệt\"}}");
        httpContext.Request.Body = new MemoryStream(payload);
        httpContext.Request.ContentLength = payload.Length;
        return httpContext;
    }
}
