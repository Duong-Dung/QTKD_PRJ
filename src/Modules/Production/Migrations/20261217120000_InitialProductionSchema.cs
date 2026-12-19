using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Qtkd.Modules.Production.Persistence;

#nullable disable

namespace Qtkd.Modules.Production.Migrations
{
    [DbContext(typeof(ProductionDbContext))]
    [Migration("20261217120000_InitialProductionSchema")]
    public partial class InitialProductionSchema : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "production");
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");

            migrationBuilder.CreateTable(
                name: "billing_periods",
                schema: "production",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    from_date = table.Column<DateOnly>(type: "date", nullable: false),
                    to_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    is_locked = table.Column<bool>(type: "boolean", nullable: false),
                    locked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    locked_by = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    closed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_periods", x => x.id);
                    table.CheckConstraint("ck_billing_periods_valid_dates", "from_date <= to_date");
                });

            migrationBuilder.CreateTable(
                name: "billing_period_unlock_logs",
                schema: "production",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unlocked_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unlocked_by_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    unlocked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_billing_period_unlock_logs", x => x.id);
                    table.ForeignKey(
                        name: "fk_billing_period_unlock_logs_billing_periods_period_id",
                        column: x => x.period_id,
                        principalSchema: "production",
                        principalTable: "billing_periods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "production_records",
                schema: "production",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    occurred_date = table.Column<DateOnly>(type: "date", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    is_reconciled = table.Column<bool>(type: "boolean", nullable: false),
                    reconciled_payment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_records", x => x.id);
                    table.CheckConstraint("ck_production_records_quantity_non_negative", "quantity >= 0");
                    table.ForeignKey(
                        name: "fk_production_records_billing_periods_period_id",
                        column: x => x.period_id,
                        principalSchema: "production",
                        principalTable: "billing_periods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_billing_periods_contract_id_period_code",
                schema: "production",
                table: "billing_periods",
                columns: new[] { "contract_id", "period_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_billing_periods_contract_id_from_date_to_date",
                schema: "production",
                table: "billing_periods",
                columns: new[] { "contract_id", "from_date", "to_date" });

            migrationBuilder.CreateIndex(
                name: "ix_billing_period_unlock_logs_period_id_unlocked_at",
                schema: "production",
                table: "billing_period_unlock_logs",
                columns: new[] { "period_id", "unlocked_at" });

            migrationBuilder.Sql(@"
                ALTER TABLE production.billing_periods
                ADD CONSTRAINT ex_billing_periods_no_overlap
                EXCLUDE USING gist (
                    contract_id WITH =,
                    daterange(from_date, to_date, '[]') WITH &&
                );
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "billing_period_unlock_logs", schema: "production");
            migrationBuilder.DropTable(name: "production_records", schema: "production");
            migrationBuilder.DropTable(name: "billing_periods", schema: "production");
        }

        protected override void BuildTargetModel(ModelBuilder modelBuilder)
        {
#pragma warning disable 612, 618
            modelBuilder
                .HasDefaultSchema("production")
                .HasAnnotation("ProductVersion", "10.0.14")
                .HasAnnotation("Relational:MaxIdentifierLength", 63);

            NpgsqlModelBuilderExtensions.UseIdentityByDefaultColumns(modelBuilder);
#pragma warning restore 612, 618
        }
    }
}
