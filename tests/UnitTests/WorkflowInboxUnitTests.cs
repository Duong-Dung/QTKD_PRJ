using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.UnitTests;

public class WorkflowInboxUnitTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Sender = Guid.NewGuid();
    private static WorkflowDbContext Database() => new(new DbContextOptionsBuilder<WorkflowDbContext>()
        .UseInMemoryDatabase("inbox-" + Guid.NewGuid()).Options);

    private sealed class Directory : IUserDirectoryLookup
    {
        public Dictionary<Guid, DirectoryUserSummary> Data { get; } = new()
        {
            [Actor] = new(Actor, "reviewer", "Người duyệt", Guid.NewGuid(), [], true),
            [Sender] = new(Sender, "sender", "Người gửi", Guid.NewGuid(), [], true)
        };
        public List<Guid[]> Calls { get; } = [];
        public Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
        {
            var keys = ids.ToArray(); Calls.Add(keys);
            return Task.FromResult<IReadOnlyDictionary<Guid, DirectoryUserSummary>>(Data.Where(x => keys.Contains(x.Key)).ToDictionary());
        }
        public Task<IReadOnlyList<DirectoryUserSummary>> GetActiveUsersByRoleAndDepartmentAsync(Guid roleId, Guid departmentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Guid?> ResolveValidActorOrDefaultAsync(Guid? preferredUserId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Documents : IWorkflowDocumentSummaryLookup
    {
        public List<WorkflowDocumentReference[]> Calls { get; } = [];
        public bool Missing { get; set; }
        public Task<IReadOnlyDictionary<WorkflowDocumentReference, WorkflowDocumentSummary>> GetSummariesAsync(
            IReadOnlyCollection<WorkflowDocumentReference> references, CancellationToken ct = default)
        {
            Calls.Add(references.ToArray());
            return Task.FromResult<IReadOnlyDictionary<WorkflowDocumentReference, WorkflowDocumentSummary>>(Missing ? new Dictionary<WorkflowDocumentReference, WorkflowDocumentSummary>()
                : references.ToDictionary(x => x, x => new WorkflowDocumentSummary(x.EntityType, x.EntityId, "HD-001", x.EntityId, "HD-001", Guid.NewGuid(), "Khách hàng")));
        }
    }

    private static async Task<WorkflowStepInstance> AddAsync(WorkflowDbContext db, Guid? assignee = null,
        WorkflowStepStatus status = WorkflowStepStatus.Pending, WorkflowInstanceStatus workflowStatus = WorkflowInstanceStatus.Running,
        WorkflowEntityType type = WorkflowEntityType.Contract, int currentOrder = 1, DateTimeOffset? submittedAt = null)
    {
        var definition = new WorkflowDefinition { Code = Guid.NewGuid().ToString(), Name = "Test", EntityType = type, IsActive = false,
            Steps = [new WorkflowStepDefinition { StepOrder = 1, Name = "Duyệt hợp đồng", AssigneeType = AssigneeType.User, AssigneeUserId = Actor }] };
        var instance = new WorkflowInstance { Definition = definition, EntityType = type, EntityId = Guid.NewGuid(),
            StartedByUserId = Sender, StartedAt = submittedAt ?? DateTimeOffset.UtcNow, Status = workflowStatus, CurrentStepOrder = currentOrder };
        var step = new WorkflowStepInstance { Instance = instance, StepDefinition = definition.Steps.Single(), StepOrder = 1,
            AssigneeUserId = assignee ?? Actor, Status = status };
        db.WorkflowStepInstances.Add(step); await db.SaveChangesAsync(); return step;
    }

    [Fact]
    public async Task FiltersInDatabase_ToCurrentAssigneePendingRunningAndCurrentOrder()
    {
        await using var db = Database();
        var included = await AddAsync(db);
        await AddAsync(db, assignee: Guid.NewGuid());
        await AddAsync(db, status: WorkflowStepStatus.Waiting);
        await AddAsync(db, status: WorkflowStepStatus.Approved);
        foreach (var terminal in Enum.GetValues<WorkflowInstanceStatus>().Where(x => x != WorkflowInstanceStatus.Running))
            await AddAsync(db, workflowStatus: terminal);
        await AddAsync(db, currentOrder: 2);
        var directory = new Directory(); var documents = new Documents();
        var page = await new WorkflowInboxService(db, directory, documents).GetAsync(Actor, new());
        Assert.Equal(1, page.TotalCount);
        var item = Assert.Single(page.Items);
        Assert.Equal(included.Id, item.StepInstanceId);
        Assert.Equal("Pending", item.Status);
        Assert.Equal("Duyệt hợp đồng", item.StepName);
        Assert.Equal(Sender, item.SubmittedByUserId);
        Assert.Equal("Người gửi", item.SubmittedByFullName);
        Assert.Equal("Khách hàng", item.CustomerName);
        Assert.True(item.DocumentSummaryAvailable);
    }

    [Fact]
    public async Task Pagination_IsStableForEqualTimestamps_AndLookupsOnlyLoadCurrentPage()
    {
        await using var db = Database();
        var time = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 15; i++) await AddAsync(db, submittedAt: time);
        var expected = await db.WorkflowStepInstances.OrderBy(x => x.Id).Skip(5).Take(5).Select(x => x.Id).ToListAsync();
        var directory = new Directory(); var documents = new Documents();
        var service = new WorkflowInboxService(db, directory, documents);
        var page = await service.GetAsync(Actor, new() { PageIndex = 2, PageSize = 5 });
        Assert.Equal(expected, page.Items.Select(x => x.StepInstanceId));
        Assert.Equal(15, page.TotalCount); Assert.Equal(3, page.TotalPages);
        Assert.True(page.HasPreviousPage); Assert.True(page.HasNextPage);
        Assert.Equal(5, Assert.Single(documents.Calls).Length);
        Assert.Equal(2, directory.Calls.Count); Assert.Equal(Sender, Assert.Single(directory.Calls[1]));
        Assert.Equal(expected, (await service.GetAsync(Actor, new() { PageIndex = 2, PageSize = 5 })).Items.Select(x => x.StepInstanceId));
    }

    [Fact]
    public async Task EntityTypeFilter_AppliesToCountAndPage_AndReturnsCanonicalName()
    {
        await using var db = Database(); await AddAsync(db); await AddAsync(db, type: WorkflowEntityType.Addendum);
        var page = await new WorkflowInboxService(db, new Directory(), new Documents()).GetAsync(Actor, new() { EntityType = "addenda" });
        Assert.Equal(1, page.TotalCount); Assert.Equal("Addendum", Assert.Single(page.Items).EntityType);
    }

    [Fact]
    public async Task MissingDocumentOrSender_IsExplicit_AndDoesNotLeakOtherReferences()
    {
        await using var db = Database(); var visible = await AddAsync(db); await AddAsync(db, assignee: Guid.NewGuid());
        var directory = new Directory(); directory.Data.Remove(Sender);
        var documents = new Documents { Missing = true };
        var result = await new WorkflowInboxService(db, directory, documents).GetAsync(Actor, new());
        var item = Assert.Single(result.Items);
        Assert.False(item.DocumentSummaryAvailable); Assert.Null(item.ContractCode); Assert.Null(item.CustomerName);
        Assert.Equal(Sender, item.SubmittedByUserId); Assert.Null(item.SubmittedByFullName);
        Assert.Equal(visible.Instance!.EntityId, Assert.Single(Assert.Single(documents.Calls)).EntityId);
    }

    [Fact]
    public async Task EmptyOrOutOfRangePage_DoesNotEnrichUnreturnedRecords()
    {
        await using var db = Database(); var directory = new Directory(); var documents = new Documents();
        var service = new WorkflowInboxService(db, directory, documents);
        var empty = await service.GetAsync(Actor, new());
        Assert.Empty(empty.Items); Assert.Equal(0, empty.TotalCount); Assert.Equal(0, empty.TotalPages);
        await AddAsync(db);
        var beyond = await service.GetAsync(Actor, new() { PageIndex = 10 });
        Assert.Empty(beyond.Items); Assert.Equal(1, beyond.TotalCount);
        Assert.Empty(documents.Calls); Assert.All(directory.Calls, x => Assert.Equal(Actor, Assert.Single(x)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrLockedActor_Returns403BeforeReadingInbox(bool locked)
    {
        await using var db = Database(); await AddAsync(db);
        var directory = new Directory();
        if (locked) directory.Data[Actor] = directory.Data[Actor] with { IsActive = false }; else directory.Data.Remove(Actor);
        var documents = new Documents();
        await Assert.ThrowsAsync<ForbiddenException>(() => new WorkflowInboxService(db, directory, documents).GetAsync(Actor, new()));
        Assert.Empty(documents.Calls);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(int.MaxValue, 100)]
    public async Task InvalidPagination_Returns400(int page, int size)
    {
        await using var db = Database();
        await Assert.ThrowsAsync<ValidationAppException>(() => new WorkflowInboxService(db, new Directory(), new Documents())
            .GetAsync(Actor, new() { PageIndex = page, PageSize = size }));
    }

    [Fact]
    public async Task EmptyActorId_Returns401()
    {
        await using var db = Database();
        await Assert.ThrowsAsync<UnauthorizedException>(() => new WorkflowInboxService(db, new Directory(), new Documents()).GetAsync(Guid.Empty, new()));
    }

    [Fact]
    public async Task InvalidEntityType_Returns400()
    {
        await using var db = Database();
        await Assert.ThrowsAsync<ValidationAppException>(() => new WorkflowInboxService(db, new Directory(), new Documents()).GetAsync(Actor, new() { EntityType = "Other" }));
    }
}
