using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Workflow.Entities;
using Xunit;

namespace Qtkd.IntegrationTests;

public class WorkflowSchemaTests
{
    private static QtkdDbContext CreateDesignModelContext()
    {
        var options = new DbContextOptionsBuilder<QtkdDbContext>();
        PostgresDbContextOptions.Configure(
            options,
            PostgresDbContextOptions.FallbackConnectionString,
            "public");
        return new QtkdDbContext(options.Options);
    }

    [Fact]
    public void QtkdDbContext_ShouldHaveNoPendingModelChanges()
    {
        using var db = CreateDesignModelContext();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void QtkdDbContext_ShouldGenerateCleanPostgreSqlMigrationScript()
    {
        using var db = CreateDesignModelContext();
        var migrator = db.GetService<IMigrator>();
        var sqlScript = migrator.GenerateScript();

        Assert.Contains("CREATE TABLE public.workflow_definitions", sqlScript);
        Assert.Contains("CREATE TABLE public.workflow_step_definitions", sqlScript);
        Assert.Contains("CREATE TABLE public.workflow_instances", sqlScript);
        Assert.Contains("CREATE TABLE public.workflow_step_instances", sqlScript);
        Assert.Contains("CREATE TABLE public.workflow_history", sqlScript);
        Assert.Contains("CREATE TABLE public.idempotency_records", sqlScript);
        Assert.Contains("uq_workflow_step_definitions_definition_id_step_order", sqlScript);
        Assert.Contains("uq_workflow_instances_entity_running", sqlScript);
        Assert.Contains("ck_workflow_step_instances_comment_required", sqlScript);
        Assert.Contains("ck_workflow_history_comment_required", sqlScript);
    }

    [Fact]
    public void QtkdDbContext_ShouldConfigureWorkflowCrossModuleForeignKeys()
    {
        using var db = CreateDesignModelContext();

        var stepDefFks = db.Model.FindEntityType(typeof(WorkflowStepDefinition))!
            .GetForeignKeys()
            .Select(fk => fk.GetConstraintName())
            .ToHashSet();
        Assert.Contains("fk_workflow_step_definitions_users_assignee_user_id", stepDefFks);
        Assert.Contains("fk_workflow_step_definitions_roles_assignee_role_id", stepDefFks);
        Assert.Contains("fk_workflow_step_definitions_departments_assignee_department_id", stepDefFks);

        var instanceFks = db.Model.FindEntityType(typeof(WorkflowInstance))!
            .GetForeignKeys()
            .Select(fk => fk.GetConstraintName())
            .ToHashSet();
        Assert.Contains("fk_workflow_instances_users_started_by_user_id", instanceFks);

        var stepInstanceFks = db.Model.FindEntityType(typeof(WorkflowStepInstance))!
            .GetForeignKeys()
            .Select(fk => fk.GetConstraintName())
            .ToHashSet();
        Assert.Contains("fk_workflow_step_instances_users_assignee_user_id", stepInstanceFks);
        Assert.Contains("fk_workflow_step_instances_users_acted_by_user_id", stepInstanceFks);

        var historyFks = db.Model.FindEntityType(typeof(WorkflowHistory))!
            .GetForeignKeys()
            .Select(fk => fk.GetConstraintName())
            .ToHashSet();
        Assert.Contains("fk_workflow_history_users_actor_user_id", historyFks);

        var idempotencyFks = db.Model.FindEntityType(typeof(IdempotencyRecord))!
            .GetForeignKeys()
            .Select(fk => fk.GetConstraintName())
            .ToHashSet();
        Assert.Contains("fk_idempotency_records_users_user_id", idempotencyFks);
    }
}
