using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.IntegrationTests;

internal sealed record DecisionData(Guid InstanceId, Guid EntityId, Guid DefinitionId, Guid[] StepIds,
    Guid Actor, Guid NextActor, string EntityType);

internal static class WorkflowDecisionTestData
{
    public static async Task<DecisionData> SeedAsync(IServiceProvider services, int count = 3, bool sameActorNext = false, bool addendum = false, bool futureEffective = false)
    {
        using var scope = services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var actor = QtkdDataSeeder.Ids.UserTpKinhDoanh; var next = sameActorNext ? actor : QtkdDataSeeder.Ids.UserTpKinhDoanh2;
        var effectiveFrom = futureEffective ? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10)) : new DateOnly(2026, 1, 1);
        var effectiveTo = futureEffective ? effectiveFrom.AddDays(90) : new DateOnly(2027, 1, 1);
        var contract = new Contract { Code = "T53-" + Guid.NewGuid().ToString("N")[..18], Title = "Decision test",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong, OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            EffectiveFrom = effectiveFrom, EffectiveTo = effectiveTo, ContractValue = 1000,
            Status = addendum ? ContractStatus.Active : ContractStatus.UnderReview };
        db.Contracts.Add(contract);
        ContractAddendum? appendix = null;
        if (addendum)
        {
            appendix = new ContractAddendum { Code = "PL53-" + Guid.NewGuid().ToString("N")[..18], Contract = contract,
                OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh, EffectiveFrom = new DateOnly(2026, 6, 1),
                ChangeType = AddendumChangeType.PaymentTerms, Status = ContractStatus.UnderReview };
            db.ContractAddenda.Add(appendix);
        }
        var type = addendum ? WorkflowEntityType.Addendum : WorkflowEntityType.Contract;
        var definition = new WorkflowDefinition { Code = "T53-" + Guid.NewGuid().ToString("N"), Name = "Frozen old definition", IsActive = false, EntityType = type,
            Steps = Enumerable.Range(1, count).Select(order => new WorkflowStepDefinition { StepOrder = order, Name = "Step " + order,
                AssigneeType = AssigneeType.User, AssigneeUserId = order == 1 ? actor : next,
                OnReject = OnRejectAction.RevisionRequested }).ToList() };
        var instance = new WorkflowInstance { Definition = definition, EntityId = appendix?.Id ?? contract.Id, EntityType = type,
            StartedByUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Steps = definition.Steps.Select(step => new WorkflowStepInstance { StepDefinition = step, StepOrder = step.StepOrder,
                AssigneeUserId = actor, Status = step.StepOrder == 1 ? WorkflowStepStatus.Pending : WorkflowStepStatus.Waiting }).ToList() };
        db.WorkflowInstances.Add(instance); await db.SaveChangesAsync();
        return new(instance.Id, instance.EntityId, definition.Id, instance.Steps.OrderBy(x => x.StepOrder).Select(x => x.Id).ToArray(), actor, next, type.ToString());
    }

    public static Task<HttpResponseMessage> PostAsync(HttpClient client, DecisionData data, string action, Guid? step = null, string? comment = "  Lý do xử lý  ") =>
        client.PostAsJsonAsync($"/api/v1/workflow/{data.InstanceId}/{action}", new { stepInstanceId = step ?? data.StepIds[0], comment });
}
