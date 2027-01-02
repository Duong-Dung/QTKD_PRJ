using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.IntegrationTests;

/// <summary>
/// TASK-101 (PB-33 - Sprint 4): Kiểm thử tích hợp đa luồng trên PostgreSQL thật
/// chứng minh chống duyệt đồng thời (Race Condition) bằng kết hợp khóa hàng FOR UPDATE NOWAIT
/// và optimistic concurrency (xmin/RowVersion).
/// </summary>
[Trait("Database", "PostgreSQL")]
[Trait("Task", "101")]
public class WorkflowDecisionConcurrencyTask101PostgresTests(PostgresWorkflowFixture fixture)
    : IClassFixture<PostgresWorkflowFixture>
{
    private IServiceProvider Services => fixture.Factory.Services;

    [PostgresWorkflowFact]
    public async Task TwoConcurrentApprovals_OnMiddleStepWithDifferentNextActor_ViaBarrier_OnlyOneSucceedsAndOneGets409()
    {
        using var client1 = fixture.Factory.CreateClient();
        using var client2 = fixture.Factory.CreateClient();
        var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 3, sameActorNext: false);
        WorkflowInboxTestData.Authenticate(client1, Services, data.Actor);
        WorkflowInboxTestData.Authenticate(client2, Services, data.Actor);

        using var barrier = new Barrier(2);
        var task1 = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await WorkflowDecisionTestData.PostAsync(client1, data, "approve", comment: "Yêu cầu song song #1");
        });
        var task2 = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await WorkflowDecisionTestData.PostAsync(client2, data, "approve", comment: "Yêu cầu song song #2");
        });

        var responses = await Task.WhenAll(task1, task2);
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order());

        var okResponse = responses.Single(r => r.StatusCode == HttpStatusCode.OK);
        var conflictResponse = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);

        var okBody = (await okResponse.Content.ReadFromJsonAsync<WorkflowDecisionResultDto>())!;
        Assert.Equal("Approved", okBody.StepStatus);
        Assert.Equal("Running", okBody.WorkflowStatus);
        Assert.Equal(2, okBody.CurrentStepOrder);
        Assert.Equal(data.StepIds[1], okBody.CurrentStepInstanceId);
        Assert.Equal(data.NextActor, okBody.CurrentAssigneeUserId);

        var problem = (await conflictResponse.Content.ReadFromJsonAsync<ProblemDetails>())!;
        Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail));

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var instance = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == data.InstanceId);
        Assert.Equal(WorkflowInstanceStatus.Running, instance.Status);
        Assert.Equal(2, instance.CurrentStepOrder);
        Assert.Equal(WorkflowStepStatus.Approved, instance.Steps.Single(x => x.Id == data.StepIds[0]).Status);
        Assert.Equal(WorkflowStepStatus.Pending, instance.Steps.Single(x => x.Id == data.StepIds[1]).Status);
        Assert.Equal(data.NextActor, instance.Steps.Single(x => x.Id == data.StepIds[1]).AssigneeUserId);
        Assert.Equal(WorkflowStepStatus.Waiting, instance.Steps.Single(x => x.Id == data.StepIds[2]).Status);
        Assert.Equal(1, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId));
        Assert.Equal(ContractStatus.UnderReview, (await db.Contracts.FindAsync(data.EntityId))!.Status);
    }

    [PostgresWorkflowFact]
    public async Task TwoConcurrentApprovals_OnFinalStep_ViaTaskCompletionSource_CompletesContractOnceAndReturns409()
    {
        using var client1 = fixture.Factory.CreateClient();
        using var client2 = fixture.Factory.CreateClient();
        var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 1);
        WorkflowInboxTestData.Authenticate(client1, Services, data.Actor);
        WorkflowInboxTestData.Authenticate(client2, Services, data.Actor);

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task1 = Task.Run(async () =>
        {
            await ready.Task;
            return await WorkflowDecisionTestData.PostAsync(client1, data, "approve", comment: "Duyệt cuối #1");
        });
        var task2 = Task.Run(async () =>
        {
            await ready.Task;
            return await WorkflowDecisionTestData.PostAsync(client2, data, "approve", comment: "Duyệt cuối #2");
        });
        ready.SetResult();

        var responses = await Task.WhenAll(task1, task2);
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order());

        var conflictResponse = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        var problem = (await conflictResponse.Content.ReadFromJsonAsync<ProblemDetails>())!;
        Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail));

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var instance = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == data.InstanceId);
        Assert.Equal(WorkflowInstanceStatus.Approved, instance.Status);
        Assert.NotNull(instance.CompletedAt);
        Assert.Equal(WorkflowStepStatus.Approved, instance.Steps.Single().Status);
        Assert.Equal(1, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId && x.Action == WorkflowAction.Approve));
        Assert.Equal(ContractStatus.Approved, (await db.Contracts.FindAsync(data.EntityId))!.Status);
    }

    [PostgresWorkflowFact]
    public async Task TwoConcurrentMixedDecisions_ApproveVsRequestRevision_ViaBarrier_LeavesConsistentState()
    {
        using var client1 = fixture.Factory.CreateClient();
        using var client2 = fixture.Factory.CreateClient();
        var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 2);
        WorkflowInboxTestData.Authenticate(client1, Services, data.Actor);
        WorkflowInboxTestData.Authenticate(client2, Services, data.Actor);

        using var barrier = new Barrier(2);
        var taskApprove = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await WorkflowDecisionTestData.PostAsync(client1, data, "approve", comment: "Đồng ý");
        });
        var taskRevision = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await WorkflowDecisionTestData.PostAsync(client2, data, "request-revision", comment: "Cần bổ sung điều khoản");
        });

        var responses = await Task.WhenAll(taskApprove, taskRevision);
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order());

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var instance = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == data.InstanceId);
        var contract = (await db.Contracts.FindAsync(data.EntityId))!;
        var decisionHistoryCount = await db.WorkflowHistory.CountAsync(
            x => x.InstanceId == data.InstanceId && x.Action != WorkflowAction.Cancel);
        Assert.Equal(1, decisionHistoryCount);

        if (instance.Status == WorkflowInstanceStatus.Running)
        {
            Assert.Equal(2, instance.CurrentStepOrder);
            Assert.Equal(WorkflowStepStatus.Approved, instance.Steps.Single(x => x.Id == data.StepIds[0]).Status);
            Assert.Equal(WorkflowStepStatus.Pending, instance.Steps.Single(x => x.Id == data.StepIds[1]).Status);
            Assert.Equal(ContractStatus.UnderReview, contract.Status);
        }
        else
        {
            Assert.Equal(WorkflowInstanceStatus.RevisionRequested, instance.Status);
            Assert.Equal(WorkflowStepStatus.RevisionRequested, instance.Steps.Single(x => x.Id == data.StepIds[0]).Status);
            Assert.Equal(WorkflowStepStatus.Cancelled, instance.Steps.Single(x => x.Id == data.StepIds[1]).Status);
            Assert.Equal(ContractStatus.RevisionRequested, contract.Status);
        }
    }

    [PostgresWorkflowFact]
    public async Task InFlightRowLock_ForUpdateNowait_ImmediatelyRejectsSecondRequestWith409AndLeavesStateClean()
    {
        using var client = fixture.Factory.CreateClient();
        var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 2);
        WorkflowInboxTestData.Authenticate(client, Services, data.Actor);

        // Giữ row lock FOR UPDATE trên PostgreSQL thật để mô phỏng 1 transaction duyệt khác đang chạy dở
        await using (var lockConn = new NpgsqlConnection(fixture.ConnectionString))
        {
            await lockConn.OpenAsync();
            await using var lockTx = await lockConn.BeginTransactionAsync();
            await using (var lockCmd = new NpgsqlCommand(
                "SELECT 1 FROM public.workflow_instances WHERE id = @id FOR UPDATE", lockConn, lockTx))
            {
                lockCmd.Parameters.AddWithValue("id", data.InstanceId);
                await lockCmd.ExecuteScalarAsync();
            }

            var conflictResponse = await WorkflowDecisionTestData.PostAsync(client, data, "approve", comment: "Bị khóa đồng thời");
            Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);

            var problem = (await conflictResponse.Content.ReadFromJsonAsync<ProblemDetails>())!;
            Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
            Assert.Contains("đang được xử lý đồng thời", problem.Detail, StringComparison.OrdinalIgnoreCase);

            await lockTx.RollbackAsync();
        }

        // Sau khi khóa được giải phóng mà chưa có thay đổi, trạng thái phải còn nguyên và lần duyệt lại phải thành công
        using (var verifyScope = Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var step = await db.WorkflowStepInstances.SingleAsync(x => x.Id == data.StepIds[0]);
            Assert.Equal(WorkflowStepStatus.Pending, step.Status);
            Assert.Equal(0, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId));
        }

        var retryResponse = await WorkflowDecisionTestData.PostAsync(client, data, "approve", comment: "Duyệt lại sau khi mở khóa");
        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
    }

    [PostgresWorkflowFact]
    public async Task OptimisticConcurrency_XminRowVersion_RejectsStaleUpdateAndStaleExpectedRowVersionWith409()
    {
        using var client = fixture.Factory.CreateClient();
        var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 2);

        // Phần A: Kiểm chứng trực tiếp token xmin trên PostgreSQL giữa 2 DbContext độc lập
        using (var scope1 = Services.CreateScope())
        using (var scope2 = Services.CreateScope())
        {
            var db1 = scope1.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            var db2 = scope2.ServiceProvider.GetRequiredService<WorkflowDbContext>();

            var stepA = await db1.WorkflowStepInstances.SingleAsync(x => x.Id == data.StepIds[0]);
            var stepB = await db2.WorkflowStepInstances.SingleAsync(x => x.Id == data.StepIds[0]);
            Assert.True(stepA.RowVersion > 0);
            Assert.Equal(stepA.RowVersion, stepB.RowVersion);

            stepA.Comment = "Cập nhật phiên bản 1";
            await db1.SaveChangesAsync();

            stepB.Comment = "Cập nhật phiên bản cũ gây xung đột xmin";
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db2.SaveChangesAsync());
        }

        // Phần B: Kiểm chứng ExpectedRowVersion qua API HTTP trả đúng 409 Conflict và không làm hỏng dữ liệu
        uint currentRowVersion;
        using (var readScope = Services.CreateScope())
        {
            var db = readScope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            currentRowVersion = await db.WorkflowStepInstances
                .AsNoTracking()
                .Where(x => x.Id == data.StepIds[0])
                .Select(x => x.RowVersion)
                .SingleAsync();
        }

        WorkflowInboxTestData.Authenticate(client, Services, data.Actor);
        var staleResponse = await client.PostAsJsonAsync(
            $"/api/v1/workflow/{data.InstanceId}/approve",
            new
            {
                stepInstanceId = data.StepIds[0],
                comment = "Gửi RowVersion cũ",
                expectedRowVersion = currentRowVersion - 1
            });
        Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);
        var staleProblem = (await staleResponse.Content.ReadFromJsonAsync<ProblemDetails>())!;
        Assert.Equal(StatusCodes.Status409Conflict, staleProblem.Status);
        Assert.Contains("RowVersion/xmin", staleProblem.Detail, StringComparison.OrdinalIgnoreCase);

        var validResponse = await client.PostAsJsonAsync(
            $"/api/v1/workflow/{data.InstanceId}/approve",
            new
            {
                stepInstanceId = data.StepIds[0],
                comment = "Gửi đúng RowVersion hiện tại",
                expectedRowVersion = currentRowVersion
            });
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
    }

    [PostgresWorkflowFact]
    public async Task FiveParallelApprovalRequests_ViaBarrier_AllowsExactlyOneSuccessAndFour409Conflicts()
    {
        const int workers = 5;
        var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 2, sameActorNext: true);

        var clients = Enumerable.Range(0, workers).Select(_ =>
        {
            var c = fixture.Factory.CreateClient();
            WorkflowInboxTestData.Authenticate(c, Services, data.Actor);
            return c;
        }).ToArray();

        try
        {
            using var barrier = new Barrier(workers);
            var tasks = clients.Select((client, index) => Task.Run(async () =>
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(10));
                return await WorkflowDecisionTestData.PostAsync(client, data, "approve", comment: $"Burst #{index + 1}");
            })).ToArray();

            var responses = await Task.WhenAll(tasks);
            Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.Equal(workers - 1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));

            foreach (var conflict in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
            {
                var problem = (await conflict.Content.ReadFromJsonAsync<ProblemDetails>())!;
                Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
                Assert.False(string.IsNullOrWhiteSpace(problem.Detail));
            }

            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var instance = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == data.InstanceId);
            Assert.Equal(WorkflowInstanceStatus.Running, instance.Status);
            Assert.Equal(2, instance.CurrentStepOrder);
            Assert.Equal(WorkflowStepStatus.Approved, instance.Steps.Single(x => x.Id == data.StepIds[0]).Status);
            Assert.Equal(WorkflowStepStatus.Pending, instance.Steps.Single(x => x.Id == data.StepIds[1]).Status);
            Assert.Equal(1, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId));
        }
        finally
        {
            foreach (var c in clients)
            {
                c.Dispose();
            }
        }
    }
}
