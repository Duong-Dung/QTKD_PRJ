using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Qtkd.Modules.Pricing.Persistence;

#nullable disable

namespace Qtkd.Modules.Pricing.Migrations
{
    [DbContext(typeof(PricingDbContext))]
    [Migration("20261217120000_InitialPricingSchema")]
    public partial class InitialPricingSchema : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "pricing");
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");

            migrationBuilder.CreateTable(
                name: "service_catalog_items",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    service_category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    default_unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_catalog_items", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "unit_of_measures",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_unit_of_measures", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "price_lists",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    version_group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    reject_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    is_used = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_lists", x => x.id);
                    table.CheckConstraint("ck_price_lists_valid_dates", "valid_from <= valid_to");
                    table.CheckConstraint("ck_price_lists_version_positive", "version >= 1");
                });

            migrationBuilder.CreateTable(
                name: "price_items",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_list_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    service_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_items", x => x.id);
                    table.CheckConstraint("ck_price_items_unit_price_non_negative", "unit_price >= 0");
                    table.ForeignKey(
                        name: "fk_price_items_price_lists_price_list_id",
                        column: x => x.price_list_id,
                        principalSchema: "pricing",
                        principalTable: "price_lists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_service_catalog_items_code",
                schema: "pricing",
                table: "service_catalog_items",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_unit_of_measures_code",
                schema: "pricing",
                table: "unit_of_measures",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_code",
                schema: "pricing",
                table: "price_lists",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_contract_id_service_category_status",
                schema: "pricing",
                table: "price_lists",
                columns: new[] { "contract_id", "service_category", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_version_group_id",
                schema: "pricing",
                table: "price_lists",
                column: "version_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_items_price_list_id_service_code",
                schema: "pricing",
                table: "price_items",
                columns: new[] { "price_list_id", "service_code" },
                unique: true);

            migrationBuilder.Sql(@"
                ALTER TABLE pricing.price_lists
                ADD CONSTRAINT ex_price_lists_effective_no_overlap
                EXCLUDE USING gist (
                    contract_id WITH =,
                    service_category WITH =,
                    daterange(valid_from, valid_to, '[]') WITH &&
                ) WHERE (status = 'Effective');
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "price_items", schema: "pricing");
            migrationBuilder.DropTable(name: "price_lists", schema: "pricing");
            migrationBuilder.DropTable(name: "service_catalog_items", schema: "pricing");
            migrationBuilder.DropTable(name: "unit_of_measures", schema: "pricing");
        }

        protected override void BuildTargetModel(ModelBuilder modelBuilder)
        {
#pragma warning disable 612, 618
            modelBuilder
                .HasDefaultSchema("pricing")
                .HasAnnotation("ProductVersion", "10.0.14")
                .HasAnnotation("Relational:MaxIdentifierLength", 63);

            NpgsqlModelBuilderExtensions.UseIdentityByDefaultColumns(modelBuilder);
#pragma warning restore 612, 618
        }
    }
}
