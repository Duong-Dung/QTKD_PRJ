using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Qtkd.BuildingBlocks.Common;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Xunit;

namespace Qtkd.UnitTests;

public class WorkflowSchemaUnitTests
{
    private static WorkflowDbContext CreateNpgsqlModelContext()
    {
        var options = new DbContextOptionsBuilder<WorkflowDbContext>();
        PostgresDbContextOptions.Configure(
            options,
            PostgresDbContextOptions.FallbackConnectionString,
            "public");
        return new WorkflowDbContext(options.Options);
    }

    private static IModel GetDesignTimeModel(WorkflowDbContext db)
        => db.GetService<IDesignTimeModel>().Model;

    [Fact]
    public void WorkflowDbContext_ShouldMapAllSixWorkflowTablesInPublicSchema()
    {
        using var db = CreateNpgsqlModelContext();

        var tables = db.Model.GetEntityTypes()
            .Select(e => new { Schema = e.GetSchema(), Table = e.GetTableName() })
            .OrderBy(x => x.Table)
            .ToList();

        Assert.Equal(6, tables.Count);
        Assert.All(tables, t => Assert.Equal("public", t.Schema));

        var tableNames = tables.Select(t => t.Table).ToList();
        Assert.Contains("workflow_definitions", tableNames);
        Assert.Contains("workflow_step_definitions", tableNames);
        Assert.Contains("workflow_instances", tableNames);
        Assert.Contains("workflow_step_instances", tableNames);
        Assert.Contains("workflow_history", tableNames);
        Assert.Contains("idempotency_records", tableNames);
    }

    [Fact]
    public void WorkflowStepDefinition_ShouldConfigureAssigneeModesAndUniqueOrder()
    {
        using var db = CreateNpgsqlModelContext();
        var entity = GetDesignTimeModel(db).FindEntityType(typeof(WorkflowStepDefinition))!;

        var columns = entity.GetProperties().Select(p => p.GetColumnName()).ToHashSet();
        Assert.Contains("assignee_type", columns);
        Assert.Contains("assignee_user_id", columns);
        Assert.Contains("assignee_role_id", columns);
        Assert.Contains("assignee_department_id", columns);
        Assert.Contains("on_reject", columns);

        var uniqueStepOrder = entity.GetIndexes()
            .Single(i => i.GetDatabaseName() == "uq_workflow_step_definitions_definition_id_step_order");
        Assert.True(uniqueStepOrder.IsUnique);
        Assert.Equal(
            new[] { "definition_id", "step_order" },
            uniqueStepOrder.Properties.Select(p => p.GetColumnName()).ToArray());

        var checkNames = entity.GetCheckConstraints().Select(c => c.Name).ToHashSet();
        Assert.Contains("ck_workflow_step_definitions_step_order", checkNames);
        Assert.Contains("ck_workflow_step_definitions_assignee_type", checkNames);
        Assert.Contains("ck_workflow_step_definitions_on_reject", checkNames);
        Assert.Contains("ck_workflow_step_definitions_assignee_by_type", checkNames);

        var assigneeCheck = entity.GetCheckConstraints()
            .Single(c => c.Name == "ck_workflow_step_definitions_assignee_by_type");
        Assert.Contains("assignee_type = 'User'", assigneeCheck.Sql);
        Assert.Contains("assignee_type = 'RoleInDepartment'", assigneeCheck.Sql);
    }

    [Fact]
    public void WorkflowInstance_ShouldConfigureSingleRunningPartialUniqueIndex()
    {
        using var db = CreateNpgsqlModelContext();
        var entity = GetDesignTimeModel(db).FindEntityType(typeof(WorkflowInstance))!;

        var runningIndex = entity.GetIndexes()
            .Single(i => i.GetDatabaseName() == "uq_workflow_instances_entity_running");
        Assert.True(runningIndex.IsUnique);
        Assert.Equal("status = 'Running'", runningIndex.GetFilter());
        Assert.Equal(
            new[] { "entity_type", "entity_id" },
            runningIndex.Properties.Select(p => p.GetColumnName()).ToArray());

        var lookupIndex = entity.GetIndexes()
            .Single(i => i.GetDatabaseName() == "ix_workflow_instances_entity_type_entity_id");
        Assert.False(lookupIndex.IsUnique);
        Assert.Null(lookupIndex.GetFilter());

        var checkNames = entity.GetCheckConstraints().Select(c => c.Name).ToHashSet();
        Assert.Contains("ck_workflow_instances_status", checkNames);
        Assert.Contains("ck_workflow_instances_entity_type", checkNames);
        Assert.Contains("ck_workflow_instances_current_step_order", checkNames);
    }

    [Fact]
    public void WorkflowStepInstanceAndHistory_ShouldRequireCommentOnRejectOrRequestRevision()
    {
        using var db = CreateNpgsqlModelContext();
        var model = GetDesignTimeModel(db);

        var stepInstance = model.FindEntityType(typeof(WorkflowStepInstance))!;
        var stepCommentCheck = stepInstance.GetCheckConstraints()
            .Single(c => c.Name == "ck_workflow_step_instances_comment_required");
        Assert.Contains("Rejected", stepCommentCheck.Sql);
        Assert.Contains("RevisionRequested", stepCommentCheck.Sql);
        Assert.Contains("btrim(comment)", stepCommentCheck.Sql);

        var pendingIndex = stepInstance.GetIndexes()
            .Single(i => i.GetDatabaseName() == "uq_workflow_step_instances_instance_pending");
        Assert.True(pendingIndex.IsUnique);
        Assert.Equal("status = 'Pending'", pendingIndex.GetFilter());

        var inboxIndex = stepInstance.GetIndexes()
            .Single(i => i.GetDatabaseName() == "ix_workflow_step_instances_assignee_user_id_status");
        Assert.Equal(
            new[] { "assignee_user_id", "status" },
            inboxIndex.Properties.Select(p => p.GetColumnName()).ToArray());

        var history = model.FindEntityType(typeof(WorkflowHistory))!;
        var historyCommentCheck = history.GetCheckConstraints()
            .Single(c => c.Name == "ck_workflow_history_comment_required");
        Assert.Contains("Reject", historyCommentCheck.Sql);
        Assert.Contains("RequestRevision", historyCommentCheck.Sql);
        Assert.Contains("btrim(comment)", historyCommentCheck.Sql);
    }

    [Fact]
    public void WorkflowEntities_ShouldConfigureRowVersionAndIdempotencyJsonb()
    {
        using var db = CreateNpgsqlModelContext();

        foreach (var clrType in new[]
        {
            typeof(WorkflowDefinition),
            typeof(WorkflowStepDefinition),
            typeof(WorkflowInstance),
            typeof(WorkflowStepInstance)
        })
        {
            var et = db.Model.FindEntityType(clrType)!;
            var rowVersion = et.FindProperty(nameof(BaseEntity.RowVersion))!;
            Assert.True(rowVersion.IsConcurrencyToken);
            Assert.Equal("xmin", rowVersion.GetColumnName());
        }

        var idempotency = db.Model.FindEntityType(typeof(IdempotencyRecord))!;
        Assert.Equal("jsonb", idempotency.FindProperty(nameof(IdempotencyRecord.ResponseBody))!.GetColumnType());
        var uniqueKey = idempotency.GetIndexes()
            .Single(i => i.GetDatabaseName() == "uq_idempotency_records_user_id_idempotency_key");
        Assert.True(uniqueKey.IsUnique);
    }
}
