using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Modules.ESign.Persistence;

#nullable disable

namespace Qtkd.Modules.ESign.Migrations;

[DbContext(typeof(ESignDbContext))]
[Migration("20261229091000_InitialESignSchema")]
public partial class InitialESignSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(name: "esign");

        migrationBuilder.CreateTable(
            name: "signing_sessions",
            schema: "esign",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                document_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                document_hash = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                provider_session_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                provider_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                signer_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                signer_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                callback_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                attempt_number = table.Column<int>(type: "integer", nullable: false),
                previous_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                signed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                failure_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                last_webhook_event_id = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                processed_webhook_count = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_signing_sessions", x => x.id);
                table.CheckConstraint(
                    "ck_signing_sessions_status",
                    "status IN ('Pending', 'Signing', 'Signed', 'Failed', 'Cancelled')");
                table.CheckConstraint(
                    "ck_signing_sessions_attempt_number",
                    "attempt_number >= 1");
            });

        migrationBuilder.CreateTable(
            name: "esign_webhook_logs",
            schema: "esign",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                event_id = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                reported_status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                payload_json = table.Column<string>(type: "jsonb", nullable: false),
                received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_esign_webhook_logs", x => x.id);
                table.ForeignKey(
                    name: "fk_esign_webhook_logs_signing_sessions_session_id",
                    column: x => x.session_id,
                    principalSchema: "esign",
                    principalTable: "signing_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_signing_sessions_document_attempt",
            schema: "esign",
            table: "signing_sessions",
            columns: new[] { "document_type", "document_id", "attempt_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_signing_sessions_provider_session_id",
            schema: "esign",
            table: "signing_sessions",
            column: "provider_session_id",
            unique: true,
            filter: "provider_session_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_signing_sessions_document_status",
            schema: "esign",
            table: "signing_sessions",
            columns: new[] { "document_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_esign_webhook_logs_event_id",
            schema: "esign",
            table: "esign_webhook_logs",
            column: "event_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_esign_webhook_logs_session_received",
            schema: "esign",
            table: "esign_webhook_logs",
            columns: new[] { "session_id", "received_at" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "esign_webhook_logs", schema: "esign");
        migrationBuilder.DropTable(name: "signing_sessions", schema: "esign");
    }
}
