using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qtkd.BuildingBlocks.Outbox.Migrations;

[DbContext(typeof(OutboxDbContext))]
[Migration("20261229090000_InitialOutboxSchema")]
public partial class InitialOutboxSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(name: "outbox");

        migrationBuilder.CreateTable(
            name: "outbox_messages",
            schema: "outbox",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                event_type = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                aggregate_id = table.Column<Guid>(type: "uuid", nullable: true),
                payload = table.Column<string>(type: "jsonb", nullable: false),
                idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                retry_count = table.Column<int>(type: "integer", nullable: false),
                max_retries = table.Column<int>(type: "integer", nullable: false),
                next_retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_outbox_messages", x => x.id);
                table.CheckConstraint(
                    "ck_outbox_messages_status",
                    "status IN ('Pending', 'Processing', 'Processed', 'Failed', 'DeadLettered')");
                table.CheckConstraint(
                    "ck_outbox_messages_retry_count",
                    "retry_count >= 0 AND max_retries >= 1");
            });

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_status_next_retry_at",
            schema: "outbox",
            table: "outbox_messages",
            columns: new[] { "status", "next_retry_at", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_idempotency_key",
            schema: "outbox",
            table: "outbox_messages",
            column: "idempotency_key",
            unique: true,
            filter: "idempotency_key IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_aggregate_id",
            schema: "outbox",
            table: "outbox_messages",
            column: "aggregate_id");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "outbox_messages",
            schema: "outbox");
    }
}
