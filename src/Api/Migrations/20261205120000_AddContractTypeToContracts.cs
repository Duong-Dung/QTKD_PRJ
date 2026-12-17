using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Api.Persistence;

#nullable disable

namespace Qtkd.Api.Migrations;

[DbContext(typeof(QtkdDbContext))]
[Migration("20261205120000_AddContractTypeToContracts")]
public partial class AddContractTypeToContracts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "contract_type",
            schema: "public",
            table: "contracts",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "contract_type",
            schema: "public",
            table: "contracts");
    }
}
