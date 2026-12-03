using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Identity.Configuration;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.IntegrationTests;

internal sealed record InboxData(Guid ReviewerA, Guid ReviewerB, Guid ContractId, string ContractCode,
    Guid AddendumId, string AddendumCode, Guid ParentContractId, string ParentContractCode,
    Guid CustomerId, string CustomerName, Guid SenderId, string SenderName, Guid ContractStepId, Guid AddendumStepId);

internal static class WorkflowInboxTestData
{
    public static void Authenticate(HttpClient client, IServiceProvider services, Guid userId, string role = "MANAGER")
    {
        using var scope = services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateAccessToken(new User { Id = userId, Username = "inbox-test" }, [role], []));
    }

    public static string SignedSubject(IServiceProvider services, string subject, bool expired = false)
    {
        using var scope = services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<JwtOptions>>().Value;
        var token = new JwtSecurityToken(options.Issuer, options.Audience, [new Claim(JwtRegisteredClaimNames.Sub, subject)],
            notBefore: DateTime.UtcNow.AddHours(-2), expires: expired ? DateTime.UtcNow.AddHours(-1) : DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SecretKey)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static async Task<InboxData> SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        User Reviewer(string name) => new() { Username = "in51_" + Guid.NewGuid().ToString("N"), FullName = name,
            Email = Guid.NewGuid().ToString("N") + "@test.local", PasswordHash = "unused", DepartmentId = QtkdDataSeeder.Ids.DeptKinhDoanh,
            UserRoles = [new UserRole { RoleId = QtkdDataSeeder.Ids.RoleManager }] };
        var a = Reviewer("Reviewer A"); var b = Reviewer("Reviewer B");
        db.Users.AddRange(a, b);
        var customer = await db.Customers.FirstAsync(x => x.Id == QtkdDataSeeder.Ids.CustomerBienDong);
        var sender = await db.Users.FirstAsync(x => x.Id == QtkdDataSeeder.Ids.UserNvKinhDoanh);
        Contract Document() => new() { Code = "IN51-" + Guid.NewGuid().ToString("N")[..16], Title = "Inbox test",
            CustomerId = customer.Id, OwnerUserId = sender.Id, Status = ContractStatus.UnderReview,
            EffectiveFrom = new DateOnly(2026, 1, 1), EffectiveTo = new DateOnly(2027, 1, 1), ContractValue = 1000 };
        var contract = Document(); var parent = Document(); parent.Status = ContractStatus.Active;
        var privateContract = Document();
        var addendum = new ContractAddendum { Code = "PL51-" + Guid.NewGuid().ToString("N")[..16], Contract = parent,
            OwnerUserId = sender.Id, ChangeType = AddendumChangeType.PaymentTerms, EffectiveFrom = new DateOnly(2026, 6, 1), Status = ContractStatus.UnderReview };
        db.Contracts.AddRange(contract, parent, privateContract); db.ContractAddenda.Add(addendum);
        var definition = new WorkflowDefinition { Code = "IN51-" + Guid.NewGuid().ToString("N"), Name = "Inbox definition", IsActive = false,
            Steps = [new WorkflowStepDefinition { StepOrder = 1, Name = "Duyệt cấp quản lý", AssigneeType = AssigneeType.User, AssigneeUserId = a.Id },
                new WorkflowStepDefinition { StepOrder = 2, Name = "Duyệt bước 2", AssigneeType = AssigneeType.User, AssigneeUserId = b.Id }] };
        db.WorkflowDefinitions.Add(definition);
        var addendumDefinition = new WorkflowDefinition { Code = "IN51-" + Guid.NewGuid().ToString("N"), Name = "Addendum inbox definition",
            EntityType = WorkflowEntityType.Addendum, IsActive = false,
            Steps = [new WorkflowStepDefinition { StepOrder = 1, Name = "Duyệt phụ lục", AssigneeType = AssigneeType.User, AssigneeUserId = a.Id }] };
        db.WorkflowDefinitions.Add(addendumDefinition);
        WorkflowStepInstance Step(Guid entityId, Guid assignee, WorkflowEntityType type = WorkflowEntityType.Contract,
            WorkflowStepStatus status = WorkflowStepStatus.Pending, WorkflowInstanceStatus instanceStatus = WorkflowInstanceStatus.Running, int stepOrder = 1)
        {
            var selectedDefinition = type == WorkflowEntityType.Addendum ? addendumDefinition : definition;
            var instance = new WorkflowInstance { Definition = selectedDefinition, EntityType = type, EntityId = entityId, StartedByUserId = sender.Id,
                StartedAt = new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero), Status = instanceStatus, CurrentStepOrder = 1 };
            var step = new WorkflowStepInstance { Instance = instance, StepDefinition = selectedDefinition.Steps.Single(x => x.StepOrder == stepOrder),
                StepOrder = stepOrder, AssigneeUserId = assignee, Status = status };
            db.WorkflowStepInstances.Add(step); return step;
        }
        var contractStep = Step(contract.Id, a.Id);
        var addendumStep = Step(addendum.Id, a.Id, WorkflowEntityType.Addendum);
        Step(privateContract.Id, b.Id);
        Step(Guid.NewGuid(), a.Id, status: WorkflowStepStatus.Waiting);
        Step(Guid.NewGuid(), a.Id, status: WorkflowStepStatus.Approved);
        Step(Guid.NewGuid(), a.Id, stepOrder: 2); // Corrupt/misaligned Pending must not become actionable.
        foreach (var terminal in Enum.GetValues<WorkflowInstanceStatus>().Where(x => x != WorkflowInstanceStatus.Running))
            Step(Guid.NewGuid(), a.Id, instanceStatus: terminal);
        await db.SaveChangesAsync();
        return new(a.Id, b.Id, contract.Id, contract.Code, addendum.Id, addendum.Code, parent.Id, parent.Code,
            customer.Id, customer.Name, sender.Id, sender.FullName, contractStep.Id, addendumStep.Id);
    }
}
