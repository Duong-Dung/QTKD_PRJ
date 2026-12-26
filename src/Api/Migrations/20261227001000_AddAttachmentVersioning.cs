using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Api.Persistence;

#nullable disable

namespace Qtkd.Api.Migrations;

[DbContext(typeof(QtkdDbContext))]
[Migration("20261227001000_AddAttachmentVersioning")]
public partial class AddAttachmentVersioning : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "version",
            schema: "public",
            table: "contract_attachments",
            type: "integer",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<Guid>(
            name: "previous_attachment_id",
            schema: "public",
            table: "contract_attachments",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "is_superseded",
            schema: "public",
            table: "contract_attachments",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "change_note",
            schema: "public",
            table: "contract_attachments",
            type: "character varying(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_contract_attachments_version_positive",
            schema: "public",
            table: "contract_attachments",
            sql: "version >= 1");

        migrationBuilder.CreateIndex(
            name: "ix_contract_attachments_previous_attachment_id",
            schema: "public",
            table: "contract_attachments",
            column: "previous_attachment_id");

        migrationBuilder.AddForeignKey(
            name: "fk_contract_attachments_contract_attachments_previous_attachment_id",
            schema: "public",
            table: "contract_attachments",
            column: "previous_attachment_id",
            principalSchema: "public",
            principalTable: "contract_attachments",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_contract_attachments_contract_attachments_previous_attachment_id",
            schema: "public",
            table: "contract_attachments");

        migrationBuilder.DropIndex(
            name: "ix_contract_attachments_previous_attachment_id",
            schema: "public",
            table: "contract_attachments");

        migrationBuilder.DropCheckConstraint(
            name: "ck_contract_attachments_version_positive",
            schema: "public",
            table: "contract_attachments");

        migrationBuilder.DropColumn(
            name: "change_note",
            schema: "public",
            table: "contract_attachments");

        migrationBuilder.DropColumn(
            name: "is_superseded",
            schema: "public",
            table: "contract_attachments");

        migrationBuilder.DropColumn(
            name: "previous_attachment_id",
            schema: "public",
            table: "contract_attachments");

        migrationBuilder.DropColumn(
            name: "version",
            schema: "public",
            table: "contract_attachments");
    }
}
