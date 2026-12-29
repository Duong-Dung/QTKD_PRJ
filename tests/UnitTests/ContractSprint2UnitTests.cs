using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Events;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Domain;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Contracts.Services;
using Qtkd.Modules.Contracts.Validators;
using Qtkd.Modules.Customers.Entities;
using Qtkd.Modules.Customers.Persistence;
using Qtkd.Modules.Customers.Services;
using Qtkd.Modules.Customers.Validators;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;
using Xunit;

namespace Qtkd.UnitTests;

/// <summary>
/// Kiểm thử đơn vị cho toàn bộ các task Sprint 2 của Hoàng:
/// - TASK-61: ContractStateMachine & chặn sửa/xóa theo trạng thái (CTR-01, CTR-04, CTR-06)
/// - TASK-64 & TASK-66: Phụ lục hợp đồng & điều khoản nối tiếp (CTR-07)
/// - TASK-47: Gửi duyệt hợp đồng & kiểm tra điều kiện CTR-02
/// - TASK-54: Đồng bộ trạng thái hợp đồng theo kết quả duyệt & domain event
/// - TASK-59: API tiến độ duyệt 3 nhóm bước & thuật toán phân công Least Loaded
/// </summary>
public class ContractSprint2UnitTests
{
    private static ContractsDbContext CreateContractsDb(string? dbName = null)
    {
        var options = new DbContextOptionsBuilder<ContractsDbContext>()
            .UseInMemoryDatabase(dbName ?? $"ContractsS2_{Guid.NewGuid()}")
            .Options;
        return new ContractsDbContext(options);
    }

    private static CustomersDbContext CreateCustomersDb(string? dbName = null)
    {
        var options = new DbContextOptionsBuilder<CustomersDbContext>()
            .UseInMemoryDatabase(dbName ?? $"CustomersS2_{Guid.NewGuid()}")
            .Options;
        return new CustomersDbContext(options);
    }

    private static WorkflowDbContext CreateWorkflowDb(string? dbName = null)
    {
        var options = new DbContextOptionsBuilder<WorkflowDbContext>()
            .UseInMemoryDatabase(dbName ?? $"WorkflowS2_{Guid.NewGuid()}")
            .Options;
        return new WorkflowDbContext(options);
    }

    private static ICustomerService CreateCustomerService(CustomersDbContext db) =>
        new CustomerService(
            db,
            new CreateCustomerValidator(),
            new UpdateCustomerValidator(),
            new UpdateCustomerStatusValidator(),
            new GetCustomersQueryValidator());

    private static Customer SeedCustomer(CustomersDbContext db, CustomerStatus status = CustomerStatus.Active)
    {
        var customer = new Customer
        {
            Id = Guid.CreateVersion7(),
            Code = $"KH-{Random.Shared.Next(1000, 9999)}",
            Name = "Công ty Logistics Biển Đông",
            TaxCode = $"03{Random.Shared.Next(10000000, 99999999)}",
            Address = "Cát Lái, TP.HCM",
            RepresentativeName = "Nguyễn Văn A",
            Status = status
        };
        db.Customers.Add(customer);
        db.SaveChanges();
        return customer;
    }

    private static Contract SeedContract(
        ContractsDbContext db,
        Guid customerId,
        ContractStatus status = ContractStatus.Draft,
        DateOnly? from = null,
        DateOnly? to = null)
    {
        var contract = new Contract
        {
            Id = Guid.CreateVersion7(),
            Code = $"HD-2026-{Random.Shared.Next(1000, 9999)}",
            CustomerId = customerId,
            Title = "Hợp đồng vận tải container",
            EffectiveFrom = from ?? new DateOnly(2026, 1, 1),
            EffectiveTo = to ?? new DateOnly(2026, 12, 31),
            ContractValue = 500_000_000m,
            Currency = "VND",
            PaymentTerms = "Thanh toán trong 30 ngày",
            ServiceTerms = "Bốc xếp và lưu bãi container",
            Status = status,
            OwnerUserId = Guid.CreateVersion7()
        };
        db.Contracts.Add(contract);
        db.SaveChanges();
        return contract;
    }

    #region TASK-61: Edit/Delete Guards & State Machine

    [Theory]
    [InlineData(ContractStatus.Draft)]
    [InlineData(ContractStatus.RevisionRequested)]
    public async Task UpdateAsync_WhenDraftOrRevisionRequested_ShouldSucceed(ContractStatus status)
    {
        using var contractsDb = CreateContractsDb();
        using var customersDb = CreateCustomersDb();
        var customer = SeedCustomer(customersDb);
        var contract = SeedContract(contractsDb, customer.Id, status);

        var service = new ContractService(
            contractsDb,
            CreateCustomerService(customersDb),
            new ContractCodeGenerator(contractsDb),
            new CreateContractValidator());

        var updated = await service.UpdateAsync(contract.Id, new UpdateContractRequest
        {
            Title = "Hợp đồng đã cập nhật",
            EffectiveFrom = new DateOnly(2026, 2, 1),
            EffectiveTo = new DateOnly(2027, 1, 31),
            ContractValue = 750_000_000m,
            Currency = "VND",
            PaymentTerms = "Thanh toán 15 ngày"
        });

        Assert.Equal("Hợp đồng đã cập nhật", updated.Title);
        Assert.Equal(750_000_000m, updated.ContractValue);
        Assert.Equal(status, updated.Status);
    }

    [Theory]
    [InlineData(ContractStatus.Submitted, "CTR-01")]
    [InlineData(ContractStatus.UnderReview, "CTR-01")]
    [InlineData(ContractStatus.Approved, "Phụ lục")]
    [InlineData(ContractStatus.Active, "Phụ lục")]
    [InlineData(ContractStatus.Rejected, "CTR-04")]
    [InlineData(ContractStatus.Cancelled, "CTR-01")]
    public async Task UpdateAsync_WhenDisallowedStatus_ShouldThrowConflictWithReason(
        ContractStatus status,
        string expectedReasonKeyword)
    {
        using var contractsDb = CreateContractsDb();
        using var customersDb = CreateCustomersDb();
        var customer = SeedCustomer(customersDb);
        var contract = SeedContract(contractsDb, customer.Id, status);

        var service = new ContractService(
            contractsDb,
            CreateCustomerService(customersDb),
            new ContractCodeGenerator(contractsDb),
            new CreateContractValidator());

        var ex = await Assert.ThrowsAsync<ConflictException>(() => service.UpdateAsync(contract.Id, new UpdateContractRequest
        {
            Title = "Cố sửa",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 100_000_000m
        }));

        Assert.Contains(expectedReasonKeyword, ex.Message);
    }

    [Fact]
    public async Task DeleteAsync_WhenDraft_ShouldDeleteSuccessfully()
    {
        using var contractsDb = CreateContractsDb();
        using var customersDb = CreateCustomersDb();
        var customer = SeedCustomer(customersDb);
        var contract = SeedContract(contractsDb, customer.Id, ContractStatus.Draft);

        var service = new ContractService(
            contractsDb,
            CreateCustomerService(customersDb),
            new ContractCodeGenerator(contractsDb),
            new CreateContractValidator());

        await service.DeleteAsync(contract.Id);

        Assert.Null(await contractsDb.Contracts.FindAsync(contract.Id));
    }

    [Theory]
    [InlineData(ContractStatus.Active, "CTR-06")]
    [InlineData(ContractStatus.Approved, "CTR-06")]
    [InlineData(ContractStatus.UnderReview, "CTR-06")]
    [InlineData(ContractStatus.Rejected, "CTR-06")]
    public async Task DeleteAsync_WhenNotDraft_ShouldThrowConflict(
        ContractStatus status,
        string expectedKeyword)
    {
        using var contractsDb = CreateContractsDb();
        using var customersDb = CreateCustomersDb();
        var customer = SeedCustomer(customersDb);
        var contract = SeedContract(contractsDb, customer.Id, status);

        var service = new ContractService(
            contractsDb,
            CreateCustomerService(customersDb),
            new ContractCodeGenerator(contractsDb),
            new CreateContractValidator());

        var ex = await Assert.ThrowsAsync<ConflictException>(() => service.DeleteAsync(contract.Id));
        Assert.Contains(expectedKeyword, ex.Message);
    }

    [Fact]
    public void ContractStateMachine_DirectDraftToApprovedAndRejectedResubmit_ShouldBeBlocked()
    {
        var draftEx = Assert.Throws<ConflictException>(() =>
            ContractStateMachine.EnsureCanTransition(ContractStatus.Draft, ContractStatus.Approved));
        Assert.Contains("CTR-03", draftEx.Message);

        var rejectedEx = Assert.Throws<ConflictException>(() =>
            ContractStateMachine.EnsureCanTransition(ContractStatus.Rejected, ContractStatus.Submitted));
        Assert.Contains("CTR-04", rejectedEx.Message);
    }

    #endregion

    #region TASK-64 & TASK-66: Contract Addenda

    [Theory]
    [InlineData(ContractStatus.Draft)]
    [InlineData(ContractStatus.UnderReview)]
    [InlineData(ContractStatus.Rejected)]
    public async Task CreateAddendum_WhenContractNotApprovedOrActive_ShouldThrowConflict(ContractStatus status)
    {
        using var contractsDb = CreateContractsDb();
        var contract = SeedContract(contractsDb, Guid.NewGuid(), status);
        var addendumService = new AddendumService(contractsDb);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            Description = "Điều chỉnh giá",
            EffectiveFrom = new DateOnly(2026, 6, 1)
        }));

        Assert.Contains("CTR-07", ex.Message);
    }

    [Fact]
    public async Task CreateAddendum_WhenDatesOverlap_ShouldThrowConflict()
    {
        using var contractsDb = CreateContractsDb();
        var contract = SeedContract(contractsDb, Guid.NewGuid(), ContractStatus.Active,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
        var addendumService = new AddendumService(contractsDb);

        await addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.ExtendTerm,
            Description = "Gia hạn lần 1",
            EffectiveFrom = new DateOnly(2026, 12, 1),
            NewEffectiveTo = new DateOnly(2027, 6, 30)
        });

        // Chồng lấn ngày hiệu lực với phụ lục gia hạn lần 1 (2026-12-01 .. 2027-06-30)
        var ex = await Assert.ThrowsAsync<ConflictException>(() => addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.ExtendTerm,
            Description = "Gia hạn lần 2 chồng thời gian",
            EffectiveFrom = new DateOnly(2027, 3, 1),
            NewEffectiveTo = new DateOnly(2027, 12, 31)
        }));

        Assert.Contains("chồng lấn", ex.Message);

        // Trùng đúng ngày hiệu lực cũng bị từ chối
        var sameDayEx = await Assert.ThrowsAsync<ConflictException>(() => addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            Description = "Đổi giá trùng ngày",
            EffectiveFrom = new DateOnly(2026, 12, 1)
        }));

        Assert.Contains("trùng", sameDayEx.Message);
    }

    [Fact]
    public async Task SequentialAddenda_WhenApprovedAndActive_ShouldResolveLatestEffectiveTerms()
    {
        using var contractsDb = CreateContractsDb();
        var contract = SeedContract(contractsDb, Guid.NewGuid(), ContractStatus.Active,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
        var addendumService = new AddendumService(contractsDb);

        var pl1 = await addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PaymentTerms,
            Description = "Đổi hạn thanh toán",
            EffectiveFrom = new DateOnly(2026, 4, 1),
            NewPaymentTerms = "Thanh toán trong 45 ngày"
        });

        var pl2 = await addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.ExtendTerm,
            Description = "Gia hạn thêm 1 năm",
            EffectiveFrom = new DateOnly(2026, 12, 31),
            NewEffectiveTo = new DateOnly(2027, 12, 31)
        });

        // Đưa PL1 và PL2 sang Approved/Active
        var trackedPl1 = await contractsDb.ContractAddenda.FindAsync(pl1.Id);
        var trackedPl2 = await contractsDb.ContractAddenda.FindAsync(pl2.Id);
        trackedPl1!.Status = ContractStatus.Active;
        trackedPl2!.Status = ContractStatus.Approved;
        await contractsDb.SaveChangesAsync();

        // Tạo PL3 trong khoảng thời gian đã gia hạn (Draft, chưa áp dụng)
        var pl3 = await addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PaymentTerms,
            Description = "Cập nhật thanh toán năm 2027",
            EffectiveFrom = new DateOnly(2027, 6, 1),
            NewPaymentTerms = "Thanh toán trong 15 ngày"
        });

        var effectiveBeforePl3Approved = await addendumService.GetEffectiveTermsAsync(contract.Id);

        Assert.Equal(new DateOnly(2027, 12, 31), effectiveBeforePl3Approved.EffectiveTo);
        Assert.Equal("Thanh toán trong 45 ngày", effectiveBeforePl3Approved.PaymentTerms);
        Assert.Equal([pl1.Code, pl2.Code], effectiveBeforePl3Approved.AppliedAddendumCodes);

        // Khi PL3 được duyệt tiếp, điều khoản thanh toán mới nhất được áp dụng nối tiếp
        var trackedPl3 = await contractsDb.ContractAddenda.FindAsync(pl3.Id);
        trackedPl3!.Status = ContractStatus.Active;
        await contractsDb.SaveChangesAsync();

        var effectiveAfterPl3 = await addendumService.GetEffectiveTermsAsync(contract.Id);
        Assert.Equal(new DateOnly(2027, 12, 31), effectiveAfterPl3.EffectiveTo);
        Assert.Equal("Thanh toán trong 15 ngày", effectiveAfterPl3.PaymentTerms);
        Assert.Equal([pl1.Code, pl2.Code, pl3.Code], effectiveAfterPl3.AppliedAddendumCodes);
    }

    #endregion

    #region TASK-47 & TASK-54: Submit & Workflow Status Sync

    [Fact]
    public async Task SubmitAsync_WhenMissingAttachment_ShouldThrow422WithMissingConditions()
    {
        using var contractsDb = CreateContractsDb();
        using var customersDb = CreateCustomersDb();
        var customer = SeedCustomer(customersDb, CustomerStatus.Active);
        var contract = SeedContract(contractsDb, customer.Id, ContractStatus.Draft);

        var service = new ContractService(
            contractsDb,
            CreateCustomerService(customersDb),
            new ContractCodeGenerator(contractsDb),
            new CreateContractValidator(),
            workflowSubmissionClient: new FakeWorkflowSubmissionClient());

        var ex = await Assert.ThrowsAsync<UnprocessableEntityException>(() => service.SubmitAsync(contract.Id));

        Assert.Contains(ex.Reasons, r => r.Contains("tệp đính kèm", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ContractStatus.Draft, (await contractsDb.Contracts.FindAsync(contract.Id))!.Status);
    }

    [Fact]
    public async Task SubmitAsync_WhenValid_ShouldTransitionToUnderReviewAndPublishEvent()
    {
        using var contractsDb = CreateContractsDb();
        using var customersDb = CreateCustomersDb();
        var customer = SeedCustomer(customersDb, CustomerStatus.Active);
        var contract = SeedContract(contractsDb, customer.Id, ContractStatus.Draft);

        contractsDb.ContractAttachments.Add(new ContractAttachment
        {
            Id = Guid.CreateVersion7(),
            ContractId = contract.Id,
            FileName = "contract.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1024,
            StoragePath = "contracts/test.pdf",
            IsMainDocument = true
        });
        await contractsDb.SaveChangesAsync();

        var fakeWorkflow = new FakeWorkflowSubmissionClient();
        var spyEvents = new SpyDomainEventPublisher();

        var service = new ContractService(
            contractsDb,
            CreateCustomerService(customersDb),
            new ContractCodeGenerator(contractsDb),
            new CreateContractValidator(),
            workflowSubmissionClient: fakeWorkflow,
            eventPublisher: spyEvents);

        var result = await service.SubmitAsync(contract.Id, new SubmitContractRequest { Comment = "Trình duyệt" }, contract.OwnerUserId, "key-1");

        Assert.Equal(ContractStatus.UnderReview, result.Contract.Status);
        Assert.Equal(1, fakeWorkflow.Calls);
        Assert.Single(spyEvents.Events);
        var evt = Assert.IsType<ContractStatusChangedEvent>(spyEvents.Events[0]);
        Assert.Equal("Draft", evt.FromStatus);
        Assert.Equal("UnderReview", evt.ToStatus);
    }

    [Fact]
    public async Task SyncStatusAsync_ShouldFollowCtr03AndCtr04AndEmitEvents()
    {
        using var contractsDb = CreateContractsDb();
        var spyEvents = new SpyDomainEventPublisher();
        var syncService = new ContractStatusSyncService(contractsDb, spyEvents);
        var actorId = Guid.NewGuid();

        // 1. Draft -> Approved trực tiếp bị chặn (CTR-03)
        var draftContract = SeedContract(contractsDb, Guid.NewGuid(), ContractStatus.Draft);
        await Assert.ThrowsAsync<ConflictException>(() =>
            syncService.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Contract", draftContract.Id, "Approved", actorId)));

        // 2. UnderReview -> Approved thành công + phát event (dùng ngày hiệu lực tương lai để không tự chuyển Active theo TASK-105)
        var futureFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        var futureTo = futureFrom.AddDays(60);
        var reviewingContract = SeedContract(contractsDb, Guid.NewGuid(), ContractStatus.UnderReview, futureFrom, futureTo);
        await syncService.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Contract", reviewingContract.Id, "Approved", actorId));
        Assert.Equal(ContractStatus.Approved, (await contractsDb.Contracts.FindAsync(reviewingContract.Id))!.Status);

        // 3. UnderReview -> Rejected lưu lý do + chặn sửa lại (CTR-04)
        var rejectedContract = SeedContract(contractsDb, Guid.NewGuid(), ContractStatus.UnderReview);
        await syncService.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Contract", rejectedContract.Id, "Rejected", actorId, "Sai điều khoản pháp lý"));
        var savedRejected = await contractsDb.Contracts.FindAsync(rejectedContract.Id);
        Assert.Equal(ContractStatus.Rejected, savedRejected!.Status);
        Assert.Equal("Sai điều khoản pháp lý", savedRejected.CancelledReason);
        Assert.Equal(2, spyEvents.Events.Count);
    }

    #endregion

    #region TASK-59: Workflow Submission & Timeline

    [Fact]
    public async Task WorkflowSubmissionAndTimeline_ShouldPickLeastLoadedUserAndReturnThreeGroups()
    {
        using var workflowDb = CreateWorkflowDb();
        var roleId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var directorId = Guid.NewGuid();

        var defId = Guid.NewGuid();
        var step1Id = Guid.NewGuid();
        var step2Id = Guid.NewGuid();
        var step3Id = Guid.NewGuid();

        workflowDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = defId,
            Code = "CONTRACT_APPROVAL",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình duyệt hợp đồng",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition { Id = step1Id, StepOrder = 1, Name = "Pháp chế rà soát", AssigneeType = AssigneeType.RoleInDepartment, AssigneeRoleId = roleId, AssigneeDepartmentId = deptId },
                new WorkflowStepDefinition { Id = step2Id, StepOrder = 2, Name = "Kế toán kiểm tra", AssigneeType = AssigneeType.User, AssigneeUserId = userA },
                new WorkflowStepDefinition { Id = step3Id, StepOrder = 3, Name = "Giám đốc phê duyệt", AssigneeType = AssigneeType.User, AssigneeUserId = directorId }
            }
        });

        // userA đã có 1 step Pending trước đó -> Least Loaded phải chọn userB (0 Pending)
        var existingInstanceId = Guid.NewGuid();
        workflowDb.WorkflowInstances.Add(new WorkflowInstance
        {
            Id = existingInstanceId,
            DefinitionId = defId,
            EntityType = WorkflowEntityType.Contract,
            EntityId = Guid.NewGuid(),
            Status = WorkflowInstanceStatus.Running,
            StartedByUserId = Guid.NewGuid()
        });
        workflowDb.WorkflowStepInstances.Add(new WorkflowStepInstance
        {
            Id = Guid.NewGuid(),
            InstanceId = existingInstanceId,
            StepDefinitionId = step1Id,
            StepOrder = 1,
            AssigneeUserId = userA,
            Status = WorkflowStepStatus.Pending
        });
        await workflowDb.SaveChangesAsync();

        var fakeLookup = new FakeUserDirectoryLookup(new Dictionary<Guid, DirectoryUserSummary>
        {
            [userA] = new(userA, "pc_an", "Nguyễn Văn An", deptId, [roleId], true),
            [userB] = new(userB, "pc_binh", "Trần Thị Bình", deptId, [roleId], true),
            [directorId] = new(directorId, "giamdoc", "Lê Giám Đốc", Guid.NewGuid(), [], true)
        });

        var submissionService = new WorkflowSubmissionService(workflowDb, fakeLookup);
        var contractId = Guid.NewGuid();
        var submitResult = await submissionService.SubmitAsync(
            new WorkflowSubmissionRequest("Contract", contractId, Guid.NewGuid(), "idem-1", "Xin duyệt"));

        Assert.Equal(userB, submitResult.CurrentAssigneeUserId);

        // Giả lập bước 1 đã Approved, bước 2 đang Pending, bước 3 đang Waiting
        var stepInstances = await workflowDb.WorkflowStepInstances
            .Where(s => s.InstanceId == submitResult.WorkflowInstanceId)
            .OrderBy(s => s.StepOrder)
            .ToListAsync();
        stepInstances[0].Status = WorkflowStepStatus.Approved;
        stepInstances[0].ActedByUserId = userB;
        stepInstances[0].ActedAt = DateTimeOffset.UtcNow;
        stepInstances[0].Comment = "Hồ sơ pháp lý đạt";
        stepInstances[1].Status = WorkflowStepStatus.Pending;
        await workflowDb.SaveChangesAsync();

        var timelineService = new WorkflowTimelineService(workflowDb, fakeLookup);
        var timeline = await timelineService.GetTimelineAsync("Contract", contractId);

        Assert.Single(timeline.CompletedSteps);
        Assert.Equal("pc_binh", timeline.CompletedSteps[0].ApproverUsername);
        Assert.Equal("Hồ sơ pháp lý đạt", timeline.CompletedSteps[0].Comment);

        Assert.Single(timeline.InProgressSteps);
        Assert.Equal(2, timeline.InProgressSteps[0].StepOrder);
        Assert.Equal("pc_an", timeline.InProgressSteps[0].AssigneeUsername);

        Assert.Single(timeline.RemainingSteps);
        Assert.Equal(3, timeline.RemainingSteps[0].StepOrder);
        Assert.Equal("giamdoc", timeline.RemainingSteps[0].PlannedAssigneeUsername);
    }

    #endregion

    #region Hardening & Review Fixes Tests

    [Fact]
    public async Task WorkflowSubmissionService_ExpiredIdempotencyKey_ShouldOverwriteWithoutDuplicateCrash()
    {
        using var workflowDb = CreateWorkflowDb();
        var userId = Guid.NewGuid();
        var approverId = Guid.NewGuid();

        workflowDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            Code = "CONTRACT_APPROVAL",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition
                {
                    Id = Guid.NewGuid(),
                    StepOrder = 1,
                    Name = "Duyệt",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = approverId
                }
            }
        });
        workflowDb.IdempotencyRecords.Add(new IdempotencyRecord
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            IdempotencyKey = "reused-after-expiry",
            RequestHash = "old-hash",
            ResponseStatus = 200,
            ResponseBody = "{}",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-5)
        });
        await workflowDb.SaveChangesAsync();

        var lookup = new FakeUserDirectoryLookup(new Dictionary<Guid, DirectoryUserSummary>
        {
            [approverId] = new(approverId, "approver", "Approver", Guid.NewGuid(), [], true)
        });

        var submissionService = new WorkflowSubmissionService(workflowDb, lookup);
        var result = await submissionService.SubmitAsync(
            new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), userId, "reused-after-expiry"));

        Assert.False(result.IsIdempotentReplay);
        Assert.Equal(1, await workflowDb.IdempotencyRecords.CountAsync(r => r.UserId == userId && r.IdempotencyKey == "reused-after-expiry"));
    }

    [Fact]
    public async Task WorkflowSubmissionService_CrossContractIdempotencyKey_ShouldThrowConflict()
    {
        using var workflowDb = CreateWorkflowDb();
        var userId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var contractA = Guid.NewGuid();
        var contractB = Guid.NewGuid();

        workflowDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            Code = "CONTRACT_APPROVAL",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition
                {
                    Id = Guid.NewGuid(),
                    StepOrder = 1,
                    Name = "Duyệt",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = approverId
                }
            }
        });
        await workflowDb.SaveChangesAsync();

        var lookup = new FakeUserDirectoryLookup(new Dictionary<Guid, DirectoryUserSummary>
        {
            [approverId] = new(approverId, "approver", "Approver", Guid.NewGuid(), [], true)
        });

        var submissionService = new WorkflowSubmissionService(workflowDb, lookup);
        await submissionService.SubmitAsync(new WorkflowSubmissionRequest("Contract", contractA, userId, "shared-key"));

        await Assert.ThrowsAsync<ConflictException>(() =>
            submissionService.FindByIdempotencyKeyAsync(userId, "shared-key", "Contract", contractB));
    }

    [Fact]
    public async Task WorkflowSubmissionService_InactiveDirectUserAssignee_ShouldThrow422()
    {
        using var workflowDb = CreateWorkflowDb();
        var inactiveUserId = Guid.NewGuid();

        workflowDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            Code = "CONTRACT_APPROVAL",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition
                {
                    Id = Guid.NewGuid(),
                    StepOrder = 1,
                    Name = "Duyệt đích danh",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = inactiveUserId
                }
            }
        });
        await workflowDb.SaveChangesAsync();

        var lookup = new FakeUserDirectoryLookup(new Dictionary<Guid, DirectoryUserSummary>
        {
            [inactiveUserId] = new(inactiveUserId, "disabled_user", "Disabled", Guid.NewGuid(), [], false)
        });

        var submissionService = new WorkflowSubmissionService(workflowDb, lookup);
        await Assert.ThrowsAsync<UnprocessableEntityException>(() =>
            submissionService.SubmitAsync(new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid())));
    }

    [Fact]
    public async Task WorkflowTimelineService_RejectedAndNotStarted_ShouldHandleRemainingStepsAndDirectNames()
    {
        using var workflowDb = CreateWorkflowDb();
        var directUserId = Guid.NewGuid();
        var defId = Guid.NewGuid();
        var step1Id = Guid.NewGuid();
        var step2Id = Guid.NewGuid();

        workflowDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = defId,
            Code = "CONTRACT_APPROVAL",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition { Id = step1Id, StepOrder = 1, Name = "Bước 1", AssigneeType = AssigneeType.User, AssigneeUserId = directUserId },
                new WorkflowStepDefinition { Id = step2Id, StepOrder = 2, Name = "Bước 2", AssigneeType = AssigneeType.User, AssigneeUserId = directUserId }
            }
        });
        await workflowDb.SaveChangesAsync();

        var lookup = new FakeUserDirectoryLookup(new Dictionary<Guid, DirectoryUserSummary>
        {
            [directUserId] = new(directUserId, "direct_mgr", "Trưởng phòng", Guid.NewGuid(), [], true)
        });

        var timelineService = new WorkflowTimelineService(workflowDb, lookup);

        // 1. NotStarted should resolve planned username/fullname
        var notStarted = await timelineService.GetTimelineAsync("Contract", Guid.NewGuid());
        Assert.Equal("NotStarted", notStarted.InstanceStatus);
        Assert.Equal(2, notStarted.RemainingSteps.Count);
        Assert.Equal("direct_mgr", notStarted.RemainingSteps[0].PlannedAssigneeUsername);

        // 2. Rejected instance should not expose dead Waiting steps in RemainingSteps
        var contractId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        workflowDb.WorkflowInstances.Add(new WorkflowInstance
        {
            Id = instanceId,
            DefinitionId = defId,
            EntityType = WorkflowEntityType.Contract,
            EntityId = contractId,
            Status = WorkflowInstanceStatus.Rejected,
            CurrentStepOrder = 1,
            StartedByUserId = Guid.NewGuid(),
            Steps =
            {
                new WorkflowStepInstance { Id = Guid.NewGuid(), InstanceId = instanceId, StepDefinitionId = step1Id, StepOrder = 1, AssigneeUserId = directUserId, ActedByUserId = directUserId, Status = WorkflowStepStatus.Rejected, Comment = "Không đạt" },
                new WorkflowStepInstance { Id = Guid.NewGuid(), InstanceId = instanceId, StepDefinitionId = step2Id, StepOrder = 2, AssigneeUserId = directUserId, Status = WorkflowStepStatus.Waiting }
            }
        });
        await workflowDb.SaveChangesAsync();

        var rejectedTimeline = await timelineService.GetTimelineAsync("Contract", contractId);
        Assert.Single(rejectedTimeline.CompletedSteps);
        Assert.Empty(rejectedTimeline.RemainingSteps);
    }

    [Fact]
    public async Task AddendumCrudAndSubmit_ShouldSupportUpdateDeleteAttachmentAndRollback()
    {
        using var contractsDb = CreateContractsDb();
        var contract = SeedContract(contractsDb, Guid.NewGuid(), ContractStatus.Active,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
        var workflowDb = CreateWorkflowDb();
        var approverId = Guid.NewGuid();
        workflowDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            Code = "ADDENDUM_APPROVAL",
            EntityType = WorkflowEntityType.Addendum,
            Name = "Quy trình phụ lục",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition { Id = Guid.NewGuid(), StepOrder = 1, Name = "Duyệt", AssigneeType = AssigneeType.User, AssigneeUserId = approverId }
            }
        });
        await workflowDb.SaveChangesAsync();

        var lookup = new FakeUserDirectoryLookup(new Dictionary<Guid, DirectoryUserSummary>
        {
            [approverId] = new(approverId, "approver", "Approver", Guid.NewGuid(), [], true),
            [contract.OwnerUserId] = new(contract.OwnerUserId, "owner", "Owner", Guid.NewGuid(), [], true)
        });

        var wfSubmission = new WorkflowSubmissionService(workflowDb, lookup);
        var spyEvents = new SpyDomainEventPublisher();
        var addendumService = new AddendumService(contractsDb, workflowSubmissionClient: wfSubmission, eventPublisher: spyEvents, userDirectoryLookup: lookup);

        // 1. PriceChange requires Description; mismatched NewEffectiveTo rejected
        await Assert.ThrowsAsync<ValidationAppException>(() => addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            Description = "",
            EffectiveFrom = new DateOnly(2026, 5, 1)
        }));

        var created = await addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            Description = "Tăng 5% phí nâng hạ",
            EffectiveFrom = new DateOnly(2026, 5, 1)
        });

        // 2. Update Draft addendum
        var updated = await addendumService.UpdateAsync(contract.Id, created.Id, new UpdateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            Description = "Tăng 8% phí nâng hạ",
            EffectiveFrom = new DateOnly(2026, 5, 2)
        });
        Assert.Equal("Tăng 8% phí nâng hạ", updated.Description);

        // 3. Submit without addendum attachment -> 422
        await Assert.ThrowsAsync<UnprocessableEntityException>(() =>
            addendumService.SubmitAsync(contract.Id, created.Id, idempotencyKey: "add-key-1"));

        // 4. Add attachment -> Submit succeeds -> Idempotent replay succeeds
        contractsDb.ContractAttachments.Add(new ContractAttachment
        {
            Id = Guid.CreateVersion7(),
            ContractId = contract.Id,
            AddendumId = created.Id,
            FileName = "addendum.pdf",
            ContentType = "application/pdf",
            SizeBytes = 512,
            StoragePath = "contracts/addendum.pdf"
        });
        await contractsDb.SaveChangesAsync();

        var submitted = await addendumService.SubmitAsync(contract.Id, created.Id, idempotencyKey: "add-key-1");
        Assert.Equal(ContractStatus.UnderReview, submitted.Status);

        var replay = await addendumService.SubmitAsync(contract.Id, created.Id, idempotencyKey: "add-key-1");
        Assert.Equal(ContractStatus.UnderReview, replay.Status);
        Assert.Equal(1, await workflowDb.WorkflowInstances.CountAsync());

        // 5. RevisionRequested -> Update allowed -> Resubmit succeeds
        var sync = new ContractStatusSyncService(contractsDb, spyEvents);
        await sync.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Addendum", created.Id, "RevisionRequested", approverId, "Bổ sung căn cứ"));
        var runningInstance = await workflowDb.WorkflowInstances.FirstAsync();
        runningInstance.Status = WorkflowInstanceStatus.RevisionRequested;
        await workflowDb.SaveChangesAsync();

        var revised = await addendumService.UpdateAsync(contract.Id, created.Id, new UpdateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            Description = "Tăng 8% phí nâng hạ theo công văn 12",
            EffectiveFrom = new DateOnly(2026, 5, 2)
        });
        Assert.Equal("Tăng 8% phí nâng hạ theo công văn 12", revised.Description);

        var resubmitted = await addendumService.SubmitAsync(contract.Id, created.Id, idempotencyKey: "add-key-2");
        Assert.Equal(ContractStatus.UnderReview, resubmitted.Status);

        // 6. Approved PriceChange reflected in EffectiveContractTermsDto.PriceChangeNotes
        await sync.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Addendum", created.Id, "Approved", approverId));
        var terms = await addendumService.GetEffectiveTermsAsync(contract.Id);
        Assert.Single(terms.PriceChangeNotes);
        Assert.Contains("Tăng 8% phí nâng hạ theo công văn 12", terms.PriceChangeNotes[0]);

        // 7. Draft addendum can be deleted; Approved cannot
        var draftToDelete = await addendumService.CreateAsync(contract.Id, new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.AddService,
            Description = "Thêm dịch vụ lưu bãi lạnh",
            EffectiveFrom = new DateOnly(2026, 6, 1)
        });
        await addendumService.DeleteAsync(contract.Id, draftToDelete.Id);
        await Assert.ThrowsAsync<NotFoundException>(() => addendumService.GetByIdAsync(contract.Id, draftToDelete.Id));
        await Assert.ThrowsAsync<ConflictException>(() => addendumService.DeleteAsync(contract.Id, created.Id));
    }

    [Fact]
    public async Task ValidatorsSyncAndUserDirectory_ShouldEnforceConstraintsAndRejectInvalidUsers()
    {
        // 1. Currency > 3 chars rejected
        var createValidator = new CreateContractValidator();
        var badCurrencyResult = createValidator.Validate(new CreateContractRequest
        {
            CustomerId = Guid.NewGuid(),
            Title = "Test currency",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 1000m,
            Currency = "USDT"
        });
        Assert.False(badCurrencyResult.IsValid);

        // 2. ContractStatusSyncService truncates > 500 char reason into CancelledReason safely
        using var contractsDb = CreateContractsDb();
        var contract = SeedContract(contractsDb, Guid.NewGuid(), ContractStatus.UnderReview);
        var sync = new ContractStatusSyncService(contractsDb);
        var longReason = new string('R', 750);
        await sync.SyncStatusAsync(new WorkflowOutcomeSyncRequest("Contract", contract.Id, "Rejected", Guid.NewGuid(), longReason));
        var updated = await contractsDb.Contracts.FindAsync(contract.Id);
        Assert.Equal(500, updated!.CancelledReason!.Length);

        // 3. UserDirectoryLookup does NOT silently fall back when explicit ID is missing/inactive
        var identityOptions = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase($"IdentityLookup_{Guid.NewGuid()}")
            .Options;
        using var identityDb = new IdentityDbContext(identityOptions);
        var deptId = Guid.NewGuid();
        var activeUserId = Guid.NewGuid();
        identityDb.Departments.Add(new Department { Id = deptId, Code = "KD", Name = "Kinh doanh", IsActive = true });
        identityDb.Users.Add(new User
        {
            Id = activeUserId,
            Username = "nv_kinhdoanh",
            PasswordHash = "hash",
            FullName = "NV KD",
            Email = "nv@qtkd.com",
            DepartmentId = deptId,
            IsActive = true
        });
        await identityDb.SaveChangesAsync();

        var dirLookup = new UserDirectoryLookup(identityDb);
        await Assert.ThrowsAsync<UnprocessableEntityException>(() =>
            dirLookup.ResolveValidActorOrDefaultAsync(Guid.NewGuid()));
        Assert.Equal(activeUserId, await dirLookup.ResolveValidActorOrDefaultAsync(null));
    }

    [Fact]
    public async Task ContractService_EnforceOwnership_ShouldBlockNonOwnerAndAllowOwner()
    {
        using var contractsDb = CreateContractsDb();
        using var customersDb = CreateCustomersDb();
        var customer = SeedCustomer(customersDb);
        var contract = SeedContract(contractsDb, customer.Id, ContractStatus.Draft);

        var service = new ContractService(
            contractsDb,
            CreateCustomerService(customersDb),
            new ContractCodeGenerator(contractsDb),
            new CreateContractValidator());

        var otherUserId = Guid.NewGuid();
        await Assert.ThrowsAsync<ForbiddenException>(() => service.UpdateAsync(contract.Id, new UpdateContractRequest
        {
            Title = "Sửa trái phép",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 100m
        }, otherUserId, enforceOwnership: true));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.DeleteAsync(contract.Id, otherUserId, enforceOwnership: true));
    }

    [Fact]
    public async Task ContractService_SubmitAsync_WhenContractSaveFails_ShouldRollbackWorkflowSubmission()
    {
        var dbName = $"Rollback_{Guid.NewGuid()}";
        var options = new DbContextOptionsBuilder<ContractsDbContext>().UseInMemoryDatabase(dbName).Options;
        using var seedDb = new ContractsDbContext(options);
        using var customersDb = CreateCustomersDb();
        var customer = SeedCustomer(customersDb, CustomerStatus.Active);
        var contract = SeedContract(seedDb, customer.Id, ContractStatus.Draft);
        seedDb.ContractAttachments.Add(new ContractAttachment
        {
            Id = Guid.CreateVersion7(),
            ContractId = contract.Id,
            FileName = "contract.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1024,
            StoragePath = "contracts/test.pdf"
        });
        await seedDb.SaveChangesAsync();

        using var failingContractsDb = new FailingSaveContractsDbContext(options);
        using var workflowDb = CreateWorkflowDb();
        var approverId = Guid.NewGuid();
        workflowDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            Code = "CONTRACT_APPROVAL",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition
                {
                    Id = Guid.NewGuid(),
                    StepOrder = 1,
                    Name = "Bước 1",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = approverId
                }
            }
        });
        await workflowDb.SaveChangesAsync();

        var lookup = new FakeUserDirectoryLookup(new Dictionary<Guid, DirectoryUserSummary>
        {
            [approverId] = new(approverId, "approver", "Approver", Guid.NewGuid(), [], true),
            [contract.OwnerUserId] = new(contract.OwnerUserId, "owner", "Owner", Guid.NewGuid(), [], true)
        });
        var wfSubmission = new WorkflowSubmissionService(workflowDb, lookup);

        var service = new ContractService(
            failingContractsDb,
            CreateCustomerService(customersDb),
            new ContractCodeGenerator(failingContractsDb),
            new CreateContractValidator(),
            workflowSubmissionClient: wfSubmission,
            userDirectoryLookup: lookup);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.SubmitAsync(contract.Id, idempotencyKey: "rollback-key-1"));

        Assert.Equal(0, await workflowDb.WorkflowInstances.CountAsync());
        Assert.Equal(0, await workflowDb.IdempotencyRecords.CountAsync());
    }

    private sealed class FailingSaveContractsDbContext : ContractsDbContext
    {
        public FailingSaveContractsDbContext(DbContextOptions<ContractsDbContext> options) : base(options)
        {
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            throw new DbUpdateConcurrencyException("Simulated concurrency failure");
    }

    #endregion

    private sealed class FakeWorkflowSubmissionClient : IWorkflowSubmissionClient
    {
        public int Calls { get; private set; }

        public Task<WorkflowSubmissionResult> SubmitAsync(WorkflowSubmissionRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new WorkflowSubmissionResult(Guid.NewGuid(), 1, Guid.NewGuid(), "Running"));
        }

        public Task<WorkflowSubmissionResult?> FindByIdempotencyKeyAsync(
            Guid userId,
            string idempotencyKey,
            string? entityType = null,
            Guid? entityId = null,
            CancellationToken ct = default) =>
            Task.FromResult<WorkflowSubmissionResult?>(null);
    }

    private sealed class SpyDomainEventPublisher : IDomainEventPublisher
    {
        public List<IDomainEvent> Events { get; } = [];

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken ct = default) where TEvent : IDomainEvent
        {
            Events.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUserDirectoryLookup : IUserDirectoryLookup
    {
        private readonly IReadOnlyDictionary<Guid, DirectoryUserSummary> _users;

        public FakeUserDirectoryLookup(IReadOnlyDictionary<Guid, DirectoryUserSummary> users) => _users = users;

        public Task<IReadOnlyList<DirectoryUserSummary>> GetActiveUsersByRoleAndDepartmentAsync(
            Guid roleId, Guid departmentId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DirectoryUserSummary>>(
                _users.Values.Where(u => u.IsActive && u.DepartmentId == departmentId && u.RoleIds.Contains(roleId)).ToList());

        public Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(
            IEnumerable<Guid> userIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, DirectoryUserSummary>>(
                userIds.Where(_users.ContainsKey).Distinct().ToDictionary(id => id, id => _users[id]));

        public Task<Guid?> ResolveValidActorOrDefaultAsync(Guid? preferredUserId, CancellationToken ct = default) =>
            Task.FromResult(preferredUserId);
    }
}
