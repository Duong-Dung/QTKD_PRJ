using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qtkd.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddContractLifecycleAndAddendumPriceItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "extended_at",
                schema: "public",
                table: "contracts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "extended_reason",
                schema: "public",
                table: "contracts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "applied_at",
                schema: "public",
                table: "contract_addenda",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_applied",
                schema: "public",
                table: "contract_addenda",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "contract_addendum_price_items",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    addendum_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    service_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    new_unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_contract_addendum_price_items", x => x.id);
                    table.CheckConstraint("ck_contract_addendum_price_items_unit_price", "new_unit_price >= 0");
                    table.ForeignKey(
                        name: "fk_contract_addendum_price_items_addendum_id",
                        column: x => x.addendum_id,
                        principalSchema: "public",
                        principalTable: "contract_addenda",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "uq_contract_addendum_price_items_addendum_service",
                schema: "public",
                table: "contract_addendum_price_items",
                columns: new[] { "addendum_id", "service_code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "contract_addendum_price_items",
                schema: "public");

            migrationBuilder.DropColumn(
                name: "extended_at",
                schema: "public",
                table: "contracts");

            migrationBuilder.DropColumn(
                name: "extended_reason",
                schema: "public",
                table: "contracts");

            migrationBuilder.DropColumn(
                name: "applied_at",
                schema: "public",
                table: "contract_addenda");

            migrationBuilder.DropColumn(
                name: "is_applied",
                schema: "public",
                table: "contract_addenda");
        }
    }
}
