using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Workflow;

namespace Qtkd.UnitTests;

public class PriceListWorkflowTask75Tests : IDisposable
{
    private readonly PricingDbContext pricing = new(new DbContextOptionsBuilder<PricingDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly ContractsDbContext contracts = new(new DbContextOptionsBuilder<ContractsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly IdentityDbContext identity = new(new DbContextOptionsBuilder<IdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly User actor;
    private readonly Contract contract = new() { Status = ContractStatus.Approved };
    private readonly PriceList price;
    private readonly PriceListWorkflowSubject subject;

    public PriceListWorkflowTask75Tests()
    {
        actor = new User { Department = new Department { Code = "KD" }, UserRoles = [new() { Role = new Role { Code = "MANAGER",
            RolePermissions = [new() { Permission = new Permission { Code = "pricing.manage" } }] } }] };
        identity.Users.Add(actor); identity.SaveChanges(); contracts.Contracts.Add(contract); contracts.SaveChanges();
        price = new PriceList { ContractId = contract.Id, ValidFrom = new(2026, 1, 1), ValidTo = new(2026, 12, 31),
            Items = [new() { ServiceCode = "CONT", UnitPrice = 1 }], RejectionReason = "Previous reason" };
        pricing.PriceLists.Add(price); pricing.SaveChanges(); subject = new(pricing, contracts);
    }

    [Theory]
    [InlineData(PriceListStatus.Draft)] [InlineData(PriceListStatus.Rejected)]
    public async Task DraftAndRejectedCanSubmit_AndClearOldReason(PriceListStatus status)
    {
        price.Status = status; await pricing.SaveChangesAsync();
        await subject.MarkSubmittedAsync(price.Id, actor.Id);
        Assert.Equal(PriceListStatus.Submitted, price.Status); Assert.Null(price.RejectionReason); Assert.Equal(actor.Id, price.UpdatedBy);
    }

    [Theory]
    [InlineData(PriceListStatus.Submitted)] [InlineData(PriceListStatus.Approved)] [InlineData(PriceListStatus.Effective)]
    [InlineData(PriceListStatus.Expired)] [InlineData(PriceListStatus.Superseded)] [InlineData(PriceListStatus.RevisionRequested)]
    public async Task OtherStatesCannotSubmit(PriceListStatus status)
    {
        price.Status = status; await pricing.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => subject.MarkSubmittedAsync(price.Id, actor.Id));
    }

    [Theory]
    [InlineData("used")] [InlineData("empty")] [InlineData("dates")] [InlineData("contract")]
    public async Task SubmissionChecksBusinessReadiness(string kind)
    {
        if (kind == "used") price.IsUsed = true;
        if (kind == "empty") pricing.PriceItems.RemoveRange(price.Items);
        if (kind == "dates") price.ValidTo = price.ValidFrom.AddDays(-1);
        if (kind == "contract") { contract.Status = ContractStatus.Draft; await contracts.SaveChangesAsync(); }
        await pricing.SaveChangesAsync();
        if (kind == "used") await Assert.ThrowsAsync<ConflictException>(() => subject.MarkSubmittedAsync(price.Id, actor.Id));
        else await Assert.ThrowsAsync<UnprocessableEntityException>(() => subject.MarkSubmittedAsync(price.Id, actor.Id));
        Assert.Equal(PriceListStatus.Draft, price.Status);
    }

    [Theory]
    [InlineData("Approved", PriceListStatus.Approved)] [InlineData("Rejected", PriceListStatus.Rejected)]
    [InlineData("RevisionRequested", PriceListStatus.Rejected)]
    public async Task OutcomesMapToPrc06EditableStates_AndPreserveApprover(string outcome, PriceListStatus expected)
    {
        price.Status = PriceListStatus.Submitted; await pricing.SaveChangesAsync();
        await subject.ApplyOutcomeAsync(new("PriceList", price.Id, outcome, actor.Id, "  Cần cập nhật  "));
        Assert.Equal(expected, price.Status); Assert.Equal(actor.Id, price.UpdatedBy);
        Assert.Equal(outcome == "Approved" ? null : "Cần cập nhật", price.RejectionReason);
    }

    [Fact]
    public async Task SummaryReasonFitsExistingColumn_WhileFullCommentBelongsToEngineHistory()
    {
        price.Status = PriceListStatus.Submitted; await pricing.SaveChangesAsync();
        await subject.ApplyOutcomeAsync(new("PriceList", price.Id, "Rejected", actor.Id, new string('x', 700)));
        Assert.Equal(500, price.RejectionReason!.Length);
    }

    [Theory]
    [InlineData("Rejected", " ")] [InlineData("RevisionRequested", null)] [InlineData("Effective", "Reason")]
    public async Task InvalidOutcomeOrMissingReason_IsRejected(string outcome, string? reason)
    {
        price.Status = PriceListStatus.Submitted; await pricing.SaveChangesAsync();
        await Assert.ThrowsAsync<ValidationAppException>(() => subject.ApplyOutcomeAsync(new("PriceList", price.Id, outcome, actor.Id, reason)));
        Assert.Equal(PriceListStatus.Submitted, price.Status);
    }

    [Fact]
    public async Task OutcomeDoesNotOverwriteAnUnsubmittedOrMissingDocument()
    {
        await Assert.ThrowsAsync<ConflictException>(() => subject.ApplyOutcomeAsync(new("PriceList", price.Id, "Approved", actor.Id)));
        await Assert.ThrowsAsync<NotFoundException>(() => subject.ApplyOutcomeAsync(new("PriceList", Guid.NewGuid(), "Approved", actor.Id)));
        await Assert.ThrowsAsync<ValidationAppException>(() => subject.ApplyOutcomeAsync(new("Contract", price.Id, "Approved", actor.Id)));
    }

    [Theory]
    [InlineData("permission")] [InlineData("inactive")] [InlineData("departmentInactive")]
    public async Task SubmitNeedsCurrentPermissionAndActiveAccount(string kind)
    {
        if (kind == "permission") identity.RolePermissions.RemoveRange(identity.RolePermissions);
        if (kind == "inactive") actor.IsActive = false;
        if (kind == "departmentInactive") actor.Department!.IsActive = false;
        await identity.SaveChangesAsync();
        var client = new Client(); var service = new PriceListWorkflowService(client, subject, new UnitOfWork(), identity);
        await Assert.ThrowsAsync<ForbiddenException>(() => service.SubmitAsync(actor.Id, price.Id, "key", null)); Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task ReplayDoesNotResetAnApprovedPriceList_AndForwardsCanonicalType()
    {
        price.Status = PriceListStatus.Approved; await pricing.SaveChangesAsync();
        var client = new Client { Replay = true };
        var service = new PriceListWorkflowService(client, subject, new UnitOfWork(), identity);
        var result = await service.SubmitAsync(actor.Id, price.Id, "retry", "Gửi duyệt");
        Assert.True(result.IsIdempotentReplay); Assert.Equal("PriceList", client.Request!.EntityType);
        Assert.Equal(actor.Id, client.Request.SubmittedByUserId); Assert.Equal(PriceListStatus.Approved, price.Status);
    }

    private sealed class UnitOfWork : IWorkflowDecisionUnitOfWork
    { public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default) => operation(ct); }
    private sealed class Client : IWorkflowSubmissionClient
    {
        public bool Replay; public int Calls; public WorkflowSubmissionRequest? Request;
        public Task<WorkflowSubmissionResult> SubmitAsync(WorkflowSubmissionRequest request, CancellationToken ct = default)
        { Calls++; Request = request; return Task.FromResult(new WorkflowSubmissionResult(Guid.NewGuid(), 1, Guid.NewGuid(), "Running", Replay)); }
        public Task<WorkflowSubmissionResult?> FindByIdempotencyKeyAsync(Guid userId, string idempotencyKey, string? entityType = null, Guid? entityId = null, CancellationToken ct = default)
            => Task.FromResult<WorkflowSubmissionResult?>(null);
    }
    public void Dispose() { pricing.Dispose(); contracts.Dispose(); identity.Dispose(); }
}
