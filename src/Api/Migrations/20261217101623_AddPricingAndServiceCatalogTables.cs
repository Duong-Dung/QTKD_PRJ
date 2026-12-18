using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qtkd.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPricingAndServiceCatalogTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "service_categories",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    display_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_categories", x => x.id);
                    table.CheckConstraint("ck_service_categories_display_order", "display_order >= 0");
                });

            migrationBuilder.CreateTable(
                name: "units_of_measure",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    symbol = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_units_of_measure", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "price_lists",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    scope = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    service_category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false, defaultValue: "VND"),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    previous_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    is_used = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    rejection_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_lists", x => x.id);
                    table.CheckConstraint("ck_price_lists_scope", "scope IN ('Customer', 'Contract', 'ServiceCategory')");
                    table.CheckConstraint("ck_price_lists_scope_target", "contract_id IS NOT NULL AND ((scope = 'Customer' AND customer_id IS NOT NULL) OR (scope = 'Contract') OR (scope = 'ServiceCategory' AND (service_category_id IS NOT NULL OR length(btrim(service_category)) > 0)))");
                    table.CheckConstraint("ck_price_lists_status", "status IN ('Draft', 'Submitted', 'Approved', 'Rejected', 'Effective', 'Superseded', 'Expired', 'RevisionRequested')");
                    table.CheckConstraint("ck_price_lists_valid_dates", "valid_from <= valid_to");
                    table.CheckConstraint("ck_price_lists_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_price_lists_contracts_contract_id",
                        column: x => x.contract_id,
                        principalSchema: "public",
                        principalTable: "contracts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_price_lists_customers_customer_id",
                        column: x => x.customer_id,
                        principalSchema: "public",
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_price_lists_previous_version_id",
                        column: x => x.previous_version_id,
                        principalSchema: "public",
                        principalTable: "price_lists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_price_lists_service_category_id",
                        column: x => x.service_category_id,
                        principalSchema: "public",
                        principalTable: "service_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "service_catalog_items",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    service_category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unit_of_measure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    default_unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    default_unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    vat_rate = table.Column<decimal>(type: "numeric(5,4)", precision: 5, scale: 4, nullable: false, defaultValue: 0.10m),
                    is_required_for_billing = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_catalog_items", x => x.id);
                    table.CheckConstraint("ck_service_catalog_items_default_unit_price", "default_unit_price >= 0");
                    table.CheckConstraint("ck_service_catalog_items_vat_rate", "vat_rate >= 0 AND vat_rate <= 1");
                    table.ForeignKey(
                        name: "fk_service_catalog_items_service_category_id",
                        column: x => x.service_category_id,
                        principalSchema: "public",
                        principalTable: "service_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_catalog_items_unit_of_measure_id",
                        column: x => x.unit_of_measure_id,
                        principalSchema: "public",
                        principalTable: "units_of_measure",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "price_items",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_list_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_catalog_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    unit_of_measure_id = table.Column<Guid>(type: "uuid", nullable: true),
                    service_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    service_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    vat_rate = table.Column<decimal>(type: "numeric(5,4)", precision: 5, scale: 4, nullable: false, defaultValue: 0.10m),
                    min_quantity = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_items", x => x.id);
                    table.CheckConstraint("ck_price_items_min_quantity", "min_quantity IS NULL OR min_quantity >= 0");
                    table.CheckConstraint("ck_price_items_unit_price", "unit_price >= 0");
                    table.CheckConstraint("ck_price_items_vat_rate", "vat_rate >= 0 AND vat_rate <= 1");
                    table.ForeignKey(
                        name: "fk_price_items_price_lists_price_list_id",
                        column: x => x.price_list_id,
                        principalSchema: "public",
                        principalTable: "price_lists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_price_items_service_catalog_item_id",
                        column: x => x.service_catalog_item_id,
                        principalSchema: "public",
                        principalTable: "service_catalog_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_price_items_unit_of_measure_id",
                        column: x => x.unit_of_measure_id,
                        principalSchema: "public",
                        principalTable: "units_of_measure",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_price_items_service_catalog_item_id",
                schema: "public",
                table: "price_items",
                column: "service_catalog_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_items_unit_of_measure_id",
                schema: "public",
                table: "price_items",
                column: "unit_of_measure_id");

            migrationBuilder.CreateIndex(
                name: "uq_price_items_price_list_id_service_code",
                schema: "public",
                table: "price_items",
                columns: new[] { "price_list_id", "service_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_contract_id",
                schema: "public",
                table: "price_lists",
                column: "contract_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_customer_id",
                schema: "public",
                table: "price_lists",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_previous_version_id",
                schema: "public",
                table: "price_lists",
                column: "previous_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_scope_status_dates",
                schema: "public",
                table: "price_lists",
                columns: new[] { "scope", "status", "valid_from", "valid_to" });

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_service_category_id",
                schema: "public",
                table: "price_lists",
                column: "service_category_id");

            migrationBuilder.CreateIndex(
                name: "uq_price_lists_code_version",
                schema: "public",
                table: "price_lists",
                columns: new[] { "code", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_service_catalog_items_service_category_id",
                schema: "public",
                table: "service_catalog_items",
                column: "service_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_catalog_items_unit_of_measure_id",
                schema: "public",
                table: "service_catalog_items",
                column: "unit_of_measure_id");

            migrationBuilder.CreateIndex(
                name: "uq_service_catalog_items_code",
                schema: "public",
                table: "service_catalog_items",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_service_categories_is_active",
                schema: "public",
                table: "service_categories",
                column: "is_active");

            migrationBuilder.CreateIndex(
                name: "uq_service_categories_code",
                schema: "public",
                table: "service_categories",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_units_of_measure_is_active",
                schema: "public",
                table: "units_of_measure",
                column: "is_active");

            migrationBuilder.CreateIndex(
                name: "uq_units_of_measure_code",
                schema: "public",
                table: "units_of_measure",
                column: "code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_items",
                schema: "public");

            migrationBuilder.DropTable(
                name: "price_lists",
                schema: "public");

            migrationBuilder.DropTable(
                name: "service_catalog_items",
                schema: "public");

            migrationBuilder.DropTable(
                name: "service_categories",
                schema: "public");

            migrationBuilder.DropTable(
                name: "units_of_measure",
                schema: "public");
        }
    }
}
