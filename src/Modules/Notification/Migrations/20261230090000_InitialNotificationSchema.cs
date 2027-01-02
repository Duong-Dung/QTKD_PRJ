using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Modules.Notification.Persistence;

#nullable disable

namespace Qtkd.Modules.Notification.Migrations;

[DbContext(typeof(NotificationDbContext))]
[Migration("20261230090000_InitialNotificationSchema")]
public partial class InitialNotificationSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(name: "notifications");

        migrationBuilder.CreateTable(
            name: "notifications",
            schema: "notifications",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                content = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                entity_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                entity_id = table.Column<Guid>(type: "uuid", nullable: true),
                is_read = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                action_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                deduplication_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notifications", x => x.id);
                table.CheckConstraint(
                    "ck_notifications_type_not_empty",
                    "length(trim(type)) > 0");
            });

        migrationBuilder.CreateIndex(
            name: "ix_notifications_user_read_created",
            schema: "notifications",
            table: "notifications",
            columns: new[] { "user_id", "is_read", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_notifications_user_created",
            schema: "notifications",
            table: "notifications",
            columns: new[] { "user_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_notifications_entity",
            schema: "notifications",
            table: "notifications",
            columns: new[] { "entity_type", "entity_id" });

        migrationBuilder.CreateIndex(
            name: "uq_notifications_deduplication_key",
            schema: "notifications",
            table: "notifications",
            column: "deduplication_key",
            unique: true,
            filter: "deduplication_key IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "notifications",
            schema: "notifications");
    }
}
