using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Accountants;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.TestSupport;

namespace Qtkd.UnitTests;

public class ContractAccountantTask85Tests : IDisposable
{
    private readonly ContractsDbContext contracts = new(new DbContextOptionsBuilder<ContractsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly IdentityDbContext identity = new(new DbContextOptionsBuilder<IdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly Task85TestAccountantStore store = new();
    private readonly Contract contract = new() { Status = ContractStatus.Approved, RowVersion = 17 };
    private readonly User admin;
    private readonly User manager;
    private readonly User accountant;
    private readonly User otherAccountant;
    private readonly Clock clock = new();
    private readonly ContractAccountantService service;
    private ContractAccountantService NewService(IContractAccountantStore storage) => new(contracts, new(identity), storage, clock);

    public ContractAccountantTask85Tests()
    {
        var accounting = new Department { Code = "TCKT" };
        var permission = new Permission { Code = "contract.assign_accountant" };
        admin = new User { Department = new Department { Code = "QT" }, UserRoles = [new() { Role = new Role { Code = "ADMIN", RolePermissions = [new() { Permission = permission }] } }] };
        manager = new User { Department = accounting, UserRoles = [new() { Role = new Role { Code = "MANAGER", RolePermissions = [new() { Permission = permission }] } }] };
        accountant = new User { Department = accounting };
        otherAccountant = new User { Department = accounting };
        identity.Users.AddRange(admin, manager, accountant, otherAccountant); identity.SaveChanges();
        contracts.Contracts.Add(contract); contracts.SaveChanges(); service = NewService(store);
    }

    private Task<ContractAccountantDto> Assign(Guid target, Guid? actorId = null) => service.AssignAsync(actorId ?? admin.Id,
        contract.Id, new() { PaymentOwnerUserId = target }, "task85-correlation");

    [Theory]
    [InlineData(ContractStatus.Approved)] [InlineData(ContractStatus.Active)]
    public async Task AssignAndReplace_PreserveContract_AndRecordBeforeAfterActorAndTime(ContractStatus status)
    {
        contract.Status = status; await contracts.SaveChangesAsync();
        var first = await Assign(accountant.Id);
        Assert.Equal(accountant.Id, first.PaymentOwnerUserId); Assert.Equal(admin.Id, first.AssignedBy); Assert.Equal(clock.GetUtcNow(), first.AssignedAt);
        var second = await Assign(otherAccountant.Id, manager.Id);
        Assert.Equal(manager.Id, second.AssignedBy); Assert.Equal(otherAccountant.Id, second.PaymentOwnerUserId);
        var audits = store.Audits.ToArray(); Assert.Equal(2, audits.Length);
        Assert.All(audits, audit =>
        {
            Assert.Equal("Contract", audit.EntityType); Assert.Equal(contract.Id.ToString(), audit.EntityId);
            Assert.Equal("AssignAccountant", audit.Action); Assert.Equal(clock.GetUtcNow(), audit.Timestamp);
            Assert.Equal("task85-correlation", audit.CorrelationId);
        });
        Assert.Null(JsonDocument.Parse(audits[0].BeforeJson!).RootElement.GetProperty("paymentOwnerUserId").GetString());
        Assert.Equal(accountant.Id, JsonDocument.Parse(audits[1].BeforeJson!).RootElement.GetProperty("paymentOwnerUserId").GetGuid());
        Assert.Equal(otherAccountant.Id, JsonDocument.Parse(audits[1].AfterJson!).RootElement.GetProperty("paymentOwnerUserId").GetGuid());
        Assert.Equal(manager.Id.ToString(), audits[1].Actor); Assert.Equal(contract.RowVersion, store.LastExpectedVersion);
        Assert.Equal(status, (await contracts.Contracts.SingleAsync()).Status); Assert.Equal(0, store.ActiveLeases);
    }

    [Fact]
    public async Task RepeatingSameAssignment_IsIdempotent()
    {
        var first = await Assign(accountant.Id); var repeated = await Assign(accountant.Id, manager.Id);
        Assert.Equal(first, repeated); Assert.Single(store.Audits);
    }

    [Theory]
    [InlineData(ContractStatus.Draft)] [InlineData(ContractStatus.Submitted)] [InlineData(ContractStatus.UnderReview)]
    [InlineData(ContractStatus.Rejected)] [InlineData(ContractStatus.RevisionRequested)]
    [InlineData(ContractStatus.Expired)] [InlineData(ContractStatus.Cancelled)]
    public async Task InvalidContractState_DoesNotAssign(ContractStatus status)
    {
        contract.Status = status; await contracts.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => Assign(accountant.Id)); Assert.Empty(store.Audits);
    }

    [Theory]
    [InlineData("noPermission")] [InlineData("wrongDepartment")] [InlineData("staff")]
    [InlineData("inactive")] [InlineData("inactiveDepartment")]
    public async Task ManagerNeedsRoleDepartmentPermissionAndActiveStatus(string kind)
    {
        if (kind == "noPermission") identity.RolePermissions.RemoveRange(identity.RolePermissions);
        if (kind == "wrongDepartment") manager.Department!.Code = "KD";
        if (kind == "staff") manager.UserRoles.Single().Role!.Code = "STAFF";
        if (kind == "inactive") manager.IsActive = false;
        if (kind == "inactiveDepartment") manager.Department!.IsActive = false;
        await identity.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => Assign(accountant.Id, manager.Id)); Assert.Empty(store.Assignments);
    }

    [Fact]
    public async Task AdminAlsoRequiresExplicitPermission_AndCannotUseTargetPermissionToAuthorize()
    {
        identity.RolePermissions.RemoveRange(identity.RolePermissions.Where(x => x.RoleId == admin.UserRoles.Single().RoleId));
        await identity.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => Assign(accountant.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => Assign(otherAccountant.Id, accountant.Id));
    }

    [Theory]
    [InlineData("inactive")] [InlineData("department")] [InlineData("departmentInactive")]
    public async Task TargetMustBeActiveAndBelongToActiveAccountingDepartment(string kind)
    {
        if (kind == "inactive") accountant.IsActive = false;
        if (kind == "department") accountant.Department!.Code = "KT";
        if (kind == "departmentInactive") accountant.Department!.IsActive = false;
        await identity.SaveChangesAsync();
        await Assert.ThrowsAsync<ValidationAppException>(() => Assign(accountant.Id)); Assert.Empty(store.Audits);
    }

    [Fact]
    public async Task InvalidOrMissingReferences_AreRejectedBeforeDependencyAccess()
    {
        var missing = NewService(new UnavailableContractAccountantStore());
        await Assert.ThrowsAsync<ValidationAppException>(() => missing.AssignAsync(admin.Id, contract.Id, new()));
        await Assert.ThrowsAsync<ValidationAppException>(() => missing.AssignAsync(admin.Id, Guid.Empty, new() { PaymentOwnerUserId = accountant.Id }));
        await Assert.ThrowsAsync<NotFoundException>(() => missing.AssignAsync(admin.Id, Guid.NewGuid(), new() { PaymentOwnerUserId = accountant.Id }));
        await Assert.ThrowsAsync<NotFoundException>(() => missing.AssignAsync(admin.Id, contract.Id, new() { PaymentOwnerUserId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task MissingTask84_ExplicitlyBlocksAssignmentAndPayment()
    {
        var unavailable = new UnavailableContractAccountantStore();
        var ex = await Assert.ThrowsAsync<ConflictException>(() => NewService(unavailable).AssignAsync(admin.Id, contract.Id, new() { PaymentOwnerUserId = accountant.Id }));
        Assert.Contains("CONTRACT_ACCOUNTANT_DEPENDENCY_NOT_READY", ex.Message);
        await Assert.ThrowsAsync<ConflictException>(() => new ContractPaymentOwnerGuard(unavailable, new(identity))
            .AcquireForStatementAsync(contract.Id, accountant.Id)); Assert.Empty(store.Assignments);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task FailedAuditOrStaleVersion_DoesNotReplaceOwnerOrAddHistory(bool auditFailure)
    {
        await Assign(accountant.Id); var before = store.Assignments[contract.Id];
        store.FailAudit = auditFailure; store.FailConcurrency = !auditFailure;
        if (auditFailure) await Assert.ThrowsAsync<InvalidOperationException>(() => Assign(otherAccountant.Id));
        else await Assert.ThrowsAsync<ConflictException>(() => Assign(otherAccountant.Id));
        Assert.Equal(before, store.Assignments[contract.Id]); Assert.Single(store.Audits); Assert.Equal(0, store.ActiveLeases);
    }

    [Fact]
    public async Task PaymentGuard_RequiresAssignmentAndCorrectActiveOwner_AndKeepsLease()
    {
        var guard = new ContractPaymentOwnerGuard(store, new(identity));
        var missing = await Assert.ThrowsAsync<ConflictException>(() => guard.AcquireForStatementAsync(contract.Id, accountant.Id));
        Assert.Contains("CONTRACT_ACCOUNTANT_REQUIRED", missing.Message);
        await Assign(accountant.Id);
        await Assert.ThrowsAsync<ForbiddenException>(() => guard.AcquireForStatementAsync(contract.Id, otherAccountant.Id));
        await using (await guard.AcquireForStatementAsync(contract.Id, accountant.Id)) Assert.Equal(1, store.ActiveLeases);
        Assert.Equal(0, store.ActiveLeases);
        accountant.IsActive = false; await identity.SaveChangesAsync();
        await Assert.ThrowsAsync<ValidationAppException>(() => guard.AcquireForStatementAsync(contract.Id, accountant.Id));
        Assert.Equal(0, store.ActiveLeases);
    }

    private sealed class Clock : TimeProvider
    { public override DateTimeOffset GetUtcNow() => new(2026, 12, 18, 8, 0, 0, TimeSpan.Zero); }
    public void Dispose() { contracts.Dispose(); identity.Dispose(); }
}
