using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.IntegrationTests;

internal static class WorkflowSubmissionTestData
{
    public static async Task<Guid> ContractAsync(IServiceProvider services, bool attachment = true)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var contract = new Contract { Code = "T46-" + Guid.NewGuid().ToString("N")[..20], Title = "TASK-46 test",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong, OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            EffectiveFrom = new DateOnly(2026, 1, 1), EffectiveTo = new DateOnly(2027, 1, 1), ContractValue = 1000 };
        if (attachment) contract.Attachments.Add(new ContractAttachment { FileName = "test.pdf", ContentType = "application/pdf",
            SizeBytes = 1, StoragePath = "test-metadata-only.pdf", IsMainDocument = true });
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        return contract.Id;
    }

    public static HttpClient AuthenticatedClient(HttpClient client, IServiceProvider services, bool owner = true)
    {
        using var scope = services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var user = new User { Id = owner ? QtkdDataSeeder.Ids.UserNvKinhDoanh : QtkdDataSeeder.Ids.UserNvKhaiThac, Username = "task46-test" };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateAccessToken(user, ["STAFF"], ["contract.submit"]));
        return client;
    }

    public static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid id, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/contracts/{id}/submit")
        { Content = JsonContent.Create(new { comment = "Đề nghị duyệt TASK-46" }) };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }
}

public class WorkflowSubmissionApiTests(QtkdWebApplicationFactory factory) : IClassFixture<QtkdWebApplicationFactory>
{
    [Fact]
    public async Task ExistingTask47Endpoint_PassesHeaderToWorkflow_AndSequentialRetriesReplay()
    {
        var id = await WorkflowSubmissionTestData.ContractAsync(factory.Services);
        using var client = WorkflowSubmissionTestData.AuthenticatedClient(factory.CreateClient(), factory.Services);
        var key = "http46-" + Guid.NewGuid();
        var firstResponse = await WorkflowSubmissionTestData.PostAsync(client, id, key);
        Assert.True(firstResponse.StatusCode == HttpStatusCode.OK, await firstResponse.Content.ReadAsStringAsync());
        var first = (await firstResponse.Content.ReadFromJsonAsync<ContractSubmitResultDto>())!;
        Assert.False(first.IsIdempotentReplay);
        var second = await WorkflowSubmissionTestData.PostAsync(client, id, key);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var replay = (await second.Content.ReadFromJsonAsync<ContractSubmitResultDto>())!;
        Assert.True(replay.IsIdempotentReplay);
        Assert.Equal(first.WorkflowInstanceId, replay.WorkflowInstanceId);
        Assert.Equal(first.CurrentAssigneeUserId, replay.CurrentAssigneeUserId);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        Assert.Equal(1, await db.WorkflowInstances.CountAsync(x => x.EntityId == id));
        Assert.Equal(3, await db.WorkflowStepInstances.CountAsync(x => x.InstanceId == first.WorkflowInstanceId));
        Assert.Equal(1, await db.IdempotencyRecords.CountAsync(x => x.IdempotencyKey == key));
    }

    [Fact]
    public async Task ExistingTask47ValidationFailure_DoesNotCreateWorkflowOrCacheFailure()
    {
        var id = await WorkflowSubmissionTestData.ContractAsync(factory.Services, attachment: false);
        using var client = WorkflowSubmissionTestData.AuthenticatedClient(factory.CreateClient(), factory.Services);
        var key = "invalid46-" + Guid.NewGuid();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await WorkflowSubmissionTestData.PostAsync(client, id, key)).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        Assert.False(await db.WorkflowInstances.AnyAsync(x => x.EntityId == id));
        Assert.False(await db.IdempotencyRecords.AnyAsync(x => x.IdempotencyKey == key));
    }

    [Fact]
    public async Task ExistingTask47OwnershipCheck_CannotSubmitOtherUsersDocument()
    {
        var id = await WorkflowSubmissionTestData.ContractAsync(factory.Services);
        using var client = WorkflowSubmissionTestData.AuthenticatedClient(factory.CreateClient(), factory.Services, owner: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await WorkflowSubmissionTestData.PostAsync(client, id, "forbidden46-" + Guid.NewGuid())).StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<WorkflowDbContext>().WorkflowInstances.AnyAsync(x => x.EntityId == id));
    }
}
