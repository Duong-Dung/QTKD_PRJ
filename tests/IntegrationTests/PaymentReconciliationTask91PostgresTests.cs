using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Payments.Reconciliation;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using static Qtkd.Api.Persistence.QtkdDataSeeder.Ids;

namespace Qtkd.IntegrationTests;

[Trait("Database", "PostgreSQL")]
public class PaymentReconciliationTask91PostgresTests(PostgresWorkflowFixture fixture) : IClassFixture<PostgresWorkflowFixture>
{
    // Only the missing payment persistence is simulated. Workflow, JWT, directory and permission queries use PostgreSQL.
    private sealed class Statement
    {
        public PaymentWorkflowState State = new(Guid.NewGuid(), PaymentStatementStatus.Calculated, 1);
        public bool FailWrite;
    }

    private sealed class Store(Statement data, PaymentsDbContext payments, WorkflowDbContext workflow) : IPaymentWorkflowStore
    {
        public Task<PaymentWorkflowState?> FindAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<PaymentWorkflowState?>(id == data.State.Id ? data.State : null);

        public Task SaveAsync(PaymentWorkflowState original, PaymentStatementStatus next, Guid actorId,
            PaymentConfirmation? confirmation, CancellationToken ct)
        {
            Assert.Same(workflow.Database.CurrentTransaction!.GetDbTransaction(), payments.Database.CurrentTransaction!.GetDbTransaction());
            if (data.FailWrite || original != data.State) throw new DbUpdateConcurrencyException();
            data.State = original with { Status = next, RowVersion = original.RowVersion + 1, Confirmation = confirmation };
            return Task.CompletedTask;
        }
    }

    private readonly Statement data = new();
    private string Root => $"/api/v1/payments/workflow/{data.State.Id}";
    private WebApplicationFactory<Program> Host() => fixture.Factory.WithWebHostBuilder(b =>
        b.ConfigureTestServices(s => s.AddScoped<IPaymentWorkflowStore>(sp => new Store(data,
            sp.GetRequiredService<PaymentsDbContext>(), sp.GetRequiredService<WorkflowDbContext>()))));

    private static HttpClient Client(WebApplicationFactory<Program> host, Guid id)
    {
        var client = host.CreateClient();
        using var scope = host.Services.CreateScope();
        var user = scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.Single(u => u.Id == id);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            scope.ServiceProvider.GetRequiredService<IJwtTokenService>().GenerateAccessToken(user, [], []));
        return client;
    }

    private static async Task<HttpResponseMessage> Approve(WebApplicationFactory<Program> host, Guid instance, Guid actor)
    {
        using var scope = host.Services.CreateScope();
        var pending = await scope.ServiceProvider.GetRequiredService<WorkflowDbContext>().WorkflowStepInstances
            .SingleAsync(x => x.InstanceId == instance && x.Status == WorkflowStepStatus.Pending);
        using var reviewer = Client(host, actor);
        return await reviewer.PostAsJsonAsync($"/api/v1/workflow/{instance}/approve", new { stepInstanceId = pending.Id });
    }

    [PostgresWorkflowFact]
    public async Task MissingAdapterFailsClosed()
    {
        using var operations = Client(fixture.Factory, UserNvKhaiThac);
        using var accounting = Client(fixture.Factory, UserTpKetoan);
        Assert.Equal(HttpStatusCode.Conflict, (await operations.PostAsJsonAsync(Root + "/reconcile", new { customerConfirmationNote = "OK" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await accounting.PostAsJsonAsync(Root + "/submit", new { })).StatusCode);
    }

    [PostgresWorkflowFact]
    public async Task SeedIsIdempotentAndDepartmentAloneIsInsufficient()
    {
        using var host = Host();
        using var operations = Client(host, UserNvKhaiThac);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        await QtkdDataSeeder.SeedAsync(db);
        var definition = await db.WorkflowDefinitions.Include(x => x.Steps)
            .SingleAsync(x => x.IsActive && x.EntityType == WorkflowEntityType.PaymentStatement);
        var steps = definition.Steps.OrderBy(x => x.StepOrder).ToArray();
        Assert.Equal(2, steps.Length);
        Assert.All(steps, x => Assert.Equal(AssigneeType.RoleInDepartment, x.AssigneeType));
        Assert.Equal(RoleManager, steps[0].AssigneeRoleId);
        Assert.Equal(DeptKeToan, steps[0].AssigneeDepartmentId);
        Assert.Equal(RoleDirector, steps[1].AssigneeRoleId);
        Assert.Equal(DeptBanGiamDoc, steps[1].AssigneeDepartmentId);
        var grant = await db.RolePermissions.SingleAsync(x => x.Role!.Code == "STAFF" && x.Permission!.Code == "payment.reconcile");
        db.RolePermissions.Remove(grant);
        await db.SaveChangesAsync();
        try
        {
            var response = await operations.PostAsJsonAsync(Root + "/reconcile", new { customerConfirmationNote = "OK" });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally
        {
            db.RolePermissions.Add(grant);
            await db.SaveChangesAsync();
        }
    }

    [PostgresWorkflowFact]
    public async Task ValidationAndPermissionsBeforeSubmission()
    {
        using var host = Host();
        using var anonymous = host.CreateClient();
        using var operations = Client(host, UserNvKhaiThac);
        using var accounting = Client(host, UserTpKetoan);
        using var sales = Client(host, UserTpKinhDoanh);
        var body = new { customerConfirmationNote = "OK" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Root + "/reconcile", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync(Root + "/reconcile", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync(Root + "/submit", new { })).StatusCode);
        foreach (var note in new[] { null, "  ", new string('x', 1001) })
            Assert.Equal(HttpStatusCode.BadRequest, (await operations.PostAsJsonAsync(Root + "/reconcile", new { customerConfirmationNote = note })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await operations.PostAsJsonAsync($"/api/v1/payments/workflow/{Guid.NewGuid()}/reconcile", body)).StatusCode);
        var response = await accounting.PostAsJsonAsync(Root + "/submit", new { });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("cần Khai thác đối soát với khách hàng trước", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]!.ToString());
        using var scope = host.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<WorkflowDbContext>().WorkflowInstances.AnyAsync(i => i.EntityId == data.State.Id));
    }

    [PostgresWorkflowFact]
    public async Task ReconcileSubmitApproveReplayAndRollback()
    {
        using var host = Host();
        using var operations = Client(host, UserNvKhaiThac);
        using var accounting = Client(host, UserTpKetoan);
        var body = new { customerConfirmationNote = "  Đã xác nhận  ", reconciledBy = UserAdmin, reconciledAt = DateTimeOffset.MinValue };
        var before = DateTimeOffset.UtcNow;
        (await operations.PostAsJsonAsync(Root + "/reconcile", body)).EnsureSuccessStatusCode();
        var proof = data.State.Confirmation!;
        Assert.Equal(UserNvKhaiThac, proof.ReconciledBy);
        Assert.InRange(proof.ReconciledAt, before, DateTimeOffset.UtcNow);
        Assert.Equal("Đã xác nhận", proof.CustomerConfirmationNote);
        Assert.Equal(PaymentStatementStatus.Reconciled, data.State.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await operations.PostAsJsonAsync(Root + "/reconcile", body)).StatusCode);

        accounting.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        data.FailWrite = true;
        Assert.Equal(HttpStatusCode.Conflict, (await accounting.PostAsJsonAsync(Root + "/submit", new { })).StatusCode);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        Assert.False(await db.WorkflowInstances.AnyAsync(i => i.EntityId == data.State.Id));
        data.FailWrite = false;
        var result = (await accounting.PostAsJsonAsync(Root + "/submit", new { })).EnsureSuccessStatusCode();
        var run = (await result.Content.ReadFromJsonAsync<WorkflowSubmissionResult>())!;
        Assert.False(run.IsIdempotentReplay);
        Assert.Equal(UserTpKetoan, run.CurrentAssigneeUserId);
        Assert.Equal(PaymentStatementStatus.Submitted, data.State.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await operations.PostAsJsonAsync(Root + "/reconcile", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Approve(host, run.WorkflowInstanceId, UserGiamDoc)).StatusCode);
        (await Approve(host, run.WorkflowInstanceId, UserTpKetoan)).EnsureSuccessStatusCode();
        Assert.Equal(PaymentStatementStatus.Submitted, data.State.Status);
        data.FailWrite = true;
        Assert.Equal(HttpStatusCode.Conflict, (await Approve(host, run.WorkflowInstanceId, UserGiamDoc)).StatusCode);
        data.FailWrite = false;
        (await Approve(host, run.WorkflowInstanceId, UserGiamDoc)).EnsureSuccessStatusCode();
        Assert.Equal(PaymentStatementStatus.Approved, data.State.Status);
        Assert.Equal(proof, data.State.Confirmation);
        Assert.Equal(HttpStatusCode.Conflict, (await operations.PostAsJsonAsync(Root + "/reconcile", body)).StatusCode);
        var replay = await accounting.PostAsJsonAsync(Root + "/submit", new { });
        Assert.True((await replay.Content.ReadFromJsonAsync<WorkflowSubmissionResult>())!.IsIdempotentReplay);
        Assert.Equal(PaymentStatementStatus.Approved, data.State.Status);
        var saved = await db.WorkflowInstances.SingleAsync(i => i.EntityId == data.State.Id);
        Assert.Equal(WorkflowInstanceStatus.Approved, saved.Status);
    }
}
