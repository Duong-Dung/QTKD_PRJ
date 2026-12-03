using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qtkd.Api.Migrations
{
    /// <inheritdoc />
    public partial class HardenWorkflowSchemaConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_workflow_step_instances_assignee_user_id_status",
                schema: "public",
                table: "workflow_step_instances",
                columns: new[] { "assignee_user_id", "status" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_workflow_step_instances_step_order",
                schema: "public",
                table: "workflow_step_instances",
                sql: "step_order >= 1");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_instances_entity_type_entity_id",
                schema: "public",
                table: "workflow_instances",
                columns: new[] { "entity_type", "entity_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_workflow_instances_current_step_order",
                schema: "public",
                table: "workflow_instances",
                sql: "current_step_order >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_workflow_history_comment_required",
                schema: "public",
                table: "workflow_history",
                sql: "action NOT IN ('Reject', 'RequestRevision') OR (comment IS NOT NULL AND length(btrim(comment)) > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_workflow_definitions_version",
                schema: "public",
                table: "workflow_definitions",
                sql: "version >= 1");

            migrationBuilder.CreateIndex(
                name: "ix_idempotency_records_expires_at",
                schema: "public",
                table: "idempotency_records",
                column: "expires_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_workflow_step_instances_assignee_user_id_status",
                schema: "public",
                table: "workflow_step_instances");

            migrationBuilder.DropCheckConstraint(
                name: "ck_workflow_step_instances_step_order",
                schema: "public",
                table: "workflow_step_instances");

            migrationBuilder.DropIndex(
                name: "ix_workflow_instances_entity_type_entity_id",
                schema: "public",
                table: "workflow_instances");

            migrationBuilder.DropCheckConstraint(
                name: "ck_workflow_instances_current_step_order",
                schema: "public",
                table: "workflow_instances");

            migrationBuilder.DropCheckConstraint(
                name: "ck_workflow_history_comment_required",
                schema: "public",
                table: "workflow_history");

            migrationBuilder.DropCheckConstraint(
                name: "ck_workflow_definitions_version",
                schema: "public",
                table: "workflow_definitions");

            migrationBuilder.DropIndex(
                name: "ix_idempotency_records_expires_at",
                schema: "public",
                table: "idempotency_records");
        }
    }
}
