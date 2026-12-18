using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qtkd.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddCancelledWorkflowStepStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_workflow_step_instances_status",
                schema: "public",
                table: "workflow_step_instances");

            migrationBuilder.AddCheckConstraint(
                name: "ck_workflow_step_instances_status",
                schema: "public",
                table: "workflow_step_instances",
                sql: "status IN ('Waiting', 'Pending', 'Approved', 'Rejected', 'RevisionRequested', 'Cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_workflow_step_instances_status",
                schema: "public",
                table: "workflow_step_instances");

            migrationBuilder.AddCheckConstraint(
                name: "ck_workflow_step_instances_status",
                schema: "public",
                table: "workflow_step_instances",
                sql: "status IN ('Waiting', 'Pending', 'Approved', 'Rejected', 'RevisionRequested')");
        }
    }
}
