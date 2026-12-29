using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Testcontainers.PostgreSql;

namespace Qtkd.IntegrationTests;

/// <summary>
/// Fixture sử dụng Testcontainers (PostgreSQL thật) cho bộ kiểm thử tích hợp TASK-49.
/// </summary>
public sealed class ContractSubmissionTestcontainersFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    public PostgresWorkflowFactory Factory { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("qtkd_task49")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        await _container.StartAsync();

        Factory = new PostgresWorkflowFactory(_container.GetConnectionString());

        // Khởi chạy host + migration + seed dữ liệu mẫu một lần trước khi chạy các test song song
        using var _ = Factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        if (Factory != null)
        {
            await Factory.DisposeAsync();
        }

        if (_container != null)
        {
            await _container.DisposeAsync();
        }
    }
}

internal static class Task49TestHelper
{
    public static async Task<Guid> SeedContractAsync(
        IServiceProvider services,
        ContractStatus status = ContractStatus.Draft,
        DateOnly? effectiveFrom = null,
        DateOnly? effectiveTo = null,
        bool withAttachment = true)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();

        var contract = new Contract
        {
            Code = "T49-" + Guid.NewGuid().ToString("N")[..20],
            Title = "Hợp đồng kiểm thử tích hợp TASK-49",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
            OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Status = status,
            EffectiveFrom = effectiveFrom ?? new DateOnly(2026, 1, 1),
            EffectiveTo = effectiveTo ?? new DateOnly(2027, 1, 1),
            ContractValue = 50_000_000m
        };

        if (withAttachment)
        {
            contract.Attachments.Add(new ContractAttachment
            {
                FileName = "hop-dong-chinh.pdf",
                ContentType = "application/pdf",
                SizeBytes = 1024,
                StoragePath = "task49/hop-dong-chinh.pdf",
                IsMainDocument = true
            });
        }

        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        return contract.Id;
    }

    public static HttpClient CreateAuthenticatedClient(HttpClient client, IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var user = new User
        {
            Id = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Username = "nv_kinhdoanh"
        };

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            jwt.GenerateAccessToken(user, ["STAFF"], ["contract.submit"]));

        return client;
    }

    public static Task<HttpResponseMessage> PostSubmitAsync(HttpClient client, Guid contractId, string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/contracts/{contractId}/submit")
        {
            Content = JsonContent.Create(new { comment = "Gửi duyệt kiểm thử TASK-49" })
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return client.SendAsync(request);
    }
}

/// <summary>
/// TASK-49: Kiểm thử tích hợp luồng gửi duyệt sử dụng Testcontainers (PostgreSQL).
/// </summary>
[Trait("Task", "49")]
[Trait("Database", "PostgreSQL")]
[Trait("Category", "Testcontainers")]
public class ContractSubmissionTask49PostgresTests(ContractSubmissionTestcontainersFixture fixture)
    : IClassFixture<ContractSubmissionTestcontainersFixture>
{
    [Fact]
    public async Task TenConcurrentHttpRequests_WithSameIdempotencyKey_ShouldCreateOnlyOneWorkflow()
    {
        // Arrange
        var contractId = await Task49TestHelper.SeedContractAsync(fixture.Factory.Services);
        var idempotencyKey = "t49-concurrent-" + Guid.NewGuid();
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Act: bắn đồng thời 10 HTTP request cùng lúc với cùng Idempotency-Key
        var tasks = Enumerable.Range(0, 10).Select(async _ =>
        {
            using var client = Task49TestHelper.CreateAuthenticatedClient(
                fixture.Factory.CreateClient(),
                fixture.Factory.Services);
            await barrier.Task;
            return await Task49TestHelper.PostSubmitAsync(client, contractId, idempotencyKey);
        }).ToArray();

        barrier.SetResult();
        var responses = await Task.WhenAll(tasks);

        // Assert HTTP responses
        foreach (var response in responses)
        {
            Assert.True(
                response.StatusCode == HttpStatusCode.OK,
                $"Expected 200 OK but got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }

        var payloads = await Task.WhenAll(
            responses.Select(r => r.Content.ReadFromJsonAsync<ContractSubmitResultDto>()));

        var distinctInstanceIds = payloads.Select(p => p!.WorkflowInstanceId).Distinct().ToList();
        Assert.Single(distinctInstanceIds);
        Assert.Equal(1, payloads.Count(p => !p!.IsIdempotentReplay));
        Assert.Equal(9, payloads.Count(p => p!.IsIdempotentReplay));

        // Assert PostgreSQL database state
        using var scope = fixture.Factory.Services.CreateScope();
        var wfDb = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var contractDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();

        var instances = await wfDb.WorkflowInstances
            .Include(i => i.Steps)
            .Include(i => i.History)
            .Where(i => i.EntityType == WorkflowEntityType.Contract && i.EntityId == contractId)
            .ToListAsync();

        Assert.Single(instances);
        Assert.Equal(WorkflowInstanceStatus.Running, instances[0].Status);
        Assert.Equal(1, instances[0].CurrentStepOrder);
        Assert.Equal(3, instances[0].Steps.Count);
        Assert.Equal(WorkflowStepStatus.Pending, instances[0].Steps.Single(s => s.StepOrder == 1).Status);
        Assert.All(instances[0].Steps.Where(s => s.StepOrder > 1), s => Assert.Equal(WorkflowStepStatus.Waiting, s.Status));
        Assert.All(instances[0].Steps, s => Assert.NotEqual(Guid.Empty, s.AssigneeUserId));
        Assert.Single(instances[0].History);

        var idemCount = await wfDb.IdempotencyRecords
            .CountAsync(r => r.UserId == QtkdDataSeeder.Ids.UserNvKinhDoanh && r.IdempotencyKey == idempotencyKey);
        Assert.Equal(1, idemCount);

        var contract = await contractDb.Contracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.Equal(ContractStatus.UnderReview, contract.Status);
    }

    [Fact]
    public async Task SubmitContract_WithoutAttachment_ShouldReturn422AndNotCreateWorkflow()
    {
        // Arrange
        var contractId = await Task49TestHelper.SeedContractAsync(
            fixture.Factory.Services,
            withAttachment: false);
        using var client = Task49TestHelper.CreateAuthenticatedClient(
            fixture.Factory.CreateClient(),
            fixture.Factory.Services);
        var key = "t49-no-file-" + Guid.NewGuid();

        // Act
        var response = await Task49TestHelper.PostSubmitAsync(client, contractId, key);

        // Assert
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("tệp đính kèm", body, StringComparison.OrdinalIgnoreCase);

        using var scope = fixture.Factory.Services.CreateScope();
        var wfDb = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var contractDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();

        Assert.False(await wfDb.WorkflowInstances.AnyAsync(i => i.EntityId == contractId));
        Assert.False(await wfDb.IdempotencyRecords.AnyAsync(r => r.IdempotencyKey == key));
        var contract = await contractDb.Contracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.Equal(ContractStatus.Draft, contract.Status);
    }

    [Theory]
    [InlineData("2026-06-01", "2026-06-01")] // Ngày kết thúc bằng ngày bắt đầu (lọt qua CHECK >= ở DB, bị CTR-02 chặn 422 lúc gửi duyệt)
    public async Task SubmitContract_WithInvalidEffectiveDates_ShouldReturn422AndNotCreateWorkflow(
        string fromDate,
        string toDate)
    {
        // Arrange
        var contractId = await Task49TestHelper.SeedContractAsync(
            fixture.Factory.Services,
            effectiveFrom: DateOnly.Parse(fromDate),
            effectiveTo: DateOnly.Parse(toDate),
            withAttachment: true);
        using var client = Task49TestHelper.CreateAuthenticatedClient(
            fixture.Factory.CreateClient(),
            fixture.Factory.Services);
        var key = "t49-bad-dates-" + Guid.NewGuid();

        // Act
        var response = await Task49TestHelper.PostSubmitAsync(client, contractId, key);

        // Assert
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("EffectiveTo", body, StringComparison.OrdinalIgnoreCase);

        using var scope = fixture.Factory.Services.CreateScope();
        var wfDb = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var contractDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();

        Assert.False(await wfDb.WorkflowInstances.AnyAsync(i => i.EntityId == contractId));
        Assert.False(await wfDb.IdempotencyRecords.AnyAsync(r => r.IdempotencyKey == key));
        var contract = await contractDb.Contracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.Equal(ContractStatus.Draft, contract.Status);
    }

    [Fact]
    public async Task PostgresCheckConstraint_ShouldRejectContractWhereEffectiveToBeforeEffectiveFrom()
    {
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => Task49TestHelper.SeedContractAsync(
            fixture.Factory.Services,
            effectiveFrom: new DateOnly(2026, 6, 10),
            effectiveTo: new DateOnly(2026, 6, 1),
            withAttachment: true));

        Assert.Contains("ck_contracts_effective_dates", ex.InnerException?.Message ?? ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(ContractStatus.UnderReview)]
    [InlineData(ContractStatus.Approved)]
    [InlineData(ContractStatus.Active)]
    [InlineData(ContractStatus.Rejected)]
    [InlineData(ContractStatus.Cancelled)]
    public async Task SubmitContract_FromDisallowedStatus_ShouldReturn409AndNotCreateWorkflow(
        ContractStatus initialStatus)
    {
        // Arrange
        var contractId = await Task49TestHelper.SeedContractAsync(
            fixture.Factory.Services,
            status: initialStatus,
            withAttachment: true);
        using var client = Task49TestHelper.CreateAuthenticatedClient(
            fixture.Factory.CreateClient(),
            fixture.Factory.Services);
        var key = "t49-bad-status-" + Guid.NewGuid();

        // Act
        var response = await Task49TestHelper.PostSubmitAsync(client, contractId, key);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        using var scope = fixture.Factory.Services.CreateScope();
        var wfDb = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var contractDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();

        Assert.False(await wfDb.WorkflowInstances.AnyAsync(i => i.EntityId == contractId));
        Assert.False(await wfDb.IdempotencyRecords.AnyAsync(r => r.IdempotencyKey == key));
        var contract = await contractDb.Contracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.Equal(initialStatus, contract.Status);
    }
}

/// <summary>
/// Kiểm thử các ca lỗi gửi duyệt (thiếu tệp, ngày hiệu lực sai, trạng thái không cho phép)
/// trên môi trường WebApplicationFactory InMemory (chạy nhanh không cần Docker).
/// </summary>
[Trait("Task", "49")]
public class ContractSubmissionErrorApiTests(QtkdWebApplicationFactory factory)
    : IClassFixture<QtkdWebApplicationFactory>
{
    [Fact]
    public async Task SubmitContract_WithoutAttachment_Returns422()
    {
        var contractId = await Task49TestHelper.SeedContractAsync(factory.Services, withAttachment: false);
        using var client = Task49TestHelper.CreateAuthenticatedClient(factory.CreateClient(), factory.Services);

        var response = await Task49TestHelper.PostSubmitAsync(client, contractId, "inmem-no-file-" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Theory]
    [InlineData("2026-06-01", "2026-06-01")]
    [InlineData("2026-06-10", "2026-06-01")]
    public async Task SubmitContract_WithInvalidEffectiveDates_Returns422(string fromDate, string toDate)
    {
        var contractId = await Task49TestHelper.SeedContractAsync(
            factory.Services,
            effectiveFrom: DateOnly.Parse(fromDate),
            effectiveTo: DateOnly.Parse(toDate),
            withAttachment: true);
        using var client = Task49TestHelper.CreateAuthenticatedClient(factory.CreateClient(), factory.Services);

        var response = await Task49TestHelper.PostSubmitAsync(client, contractId, "inmem-bad-date-" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Theory]
    [InlineData(ContractStatus.UnderReview)]
    [InlineData(ContractStatus.Approved)]
    [InlineData(ContractStatus.Active)]
    [InlineData(ContractStatus.Rejected)]
    [InlineData(ContractStatus.Cancelled)]
    public async Task SubmitContract_FromDisallowedStatus_Returns409(ContractStatus initialStatus)
    {
        var contractId = await Task49TestHelper.SeedContractAsync(
            factory.Services,
            status: initialStatus,
            withAttachment: true);
        using var client = Task49TestHelper.CreateAuthenticatedClient(factory.CreateClient(), factory.Services);

        var response = await Task49TestHelper.PostSubmitAsync(client, contractId, "inmem-bad-status-" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
}
