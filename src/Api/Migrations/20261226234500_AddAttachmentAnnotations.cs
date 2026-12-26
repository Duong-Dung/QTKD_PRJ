using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Api.Persistence;

#nullable disable

namespace Qtkd.Api.Migrations;

[DbContext(typeof(QtkdDbContext))]
[Migration("20261226234500_AddAttachmentAnnotations")]
public partial class AddAttachmentAnnotations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "attachment_annotations",
            schema: "public",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attachment_id = table.Column<Guid>(type: "uuid", nullable: false),
                contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                addendum_id = table.Column<Guid>(type: "uuid", nullable: true),
                workflow_instance_id = table.Column<Guid>(type: "uuid", nullable: true),
                page_number = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                pos_x = table.Column<decimal>(type: "numeric(6,3)", precision: 6, scale: 3, nullable: false),
                pos_y = table.Column<decimal>(type: "numeric(6,3)", precision: 6, scale: 3, nullable: false),
                width = table.Column<decimal>(type: "numeric(6,3)", precision: 6, scale: 3, nullable: true),
                height = table.Column<decimal>(type: "numeric(6,3)", precision: 6, scale: 3, nullable: true),
                content = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                author_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                author_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                resolved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                resolved_by_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_attachment_annotations", x => x.id);
                table.CheckConstraint("ck_attachment_annotations_page_positive", "page_number >= 1");
                table.CheckConstraint("ck_attachment_annotations_pos_x", "pos_x >= 0 AND pos_x <= 100");
                table.CheckConstraint("ck_attachment_annotations_pos_y", "pos_y >= 0 AND pos_y <= 100");
                table.CheckConstraint("ck_attachment_annotations_width", "width IS NULL OR (width > 0 AND width <= 100)");
                table.CheckConstraint("ck_attachment_annotations_height", "height IS NULL OR (height > 0 AND height <= 100)");
                table.ForeignKey(
                    name: "fk_attachment_annotations_contract_attachments_attachment_id",
                    column: x => x.attachment_id,
                    principalSchema: "public",
                    principalTable: "contract_attachments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_attachment_annotations_attachment_id",
            schema: "public",
            table: "attachment_annotations",
            column: "attachment_id");

        migrationBuilder.CreateIndex(
            name: "ix_attachment_annotations_contract_id",
            schema: "public",
            table: "attachment_annotations",
            column: "contract_id");

        migrationBuilder.CreateIndex(
            name: "ix_attachment_annotations_addendum_id",
            schema: "public",
            table: "attachment_annotations",
            column: "addendum_id");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "attachment_annotations",
            schema: "public");
    }
}
