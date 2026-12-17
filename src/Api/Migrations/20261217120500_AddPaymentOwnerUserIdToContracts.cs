using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Api.Persistence;

#nullable disable

namespace Qtkd.Api.Migrations;

[DbContext(typeof(QtkdDbContext))]
[Migration("20261217120500_AddPaymentOwnerUserIdToContracts")]
public partial class AddPaymentOwnerUserIdToContracts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "payment_owner_user_id",
            schema: "public",
            table: "contracts",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_contracts_payment_owner_user_id",
            schema: "public",
            table: "contracts",
            column: "payment_owner_user_id");

        migrationBuilder.AddForeignKey(
            name: "fk_contracts_users_payment_owner_user_id",
            schema: "public",
            table: "contracts",
            column: "payment_owner_user_id",
            principalSchema: "public",
            principalTable: "users",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_contracts_users_payment_owner_user_id",
            schema: "public",
            table: "contracts");

        migrationBuilder.DropIndex(
            name: "ix_contracts_payment_owner_user_id",
            schema: "public",
            table: "contracts");

        migrationBuilder.DropColumn(
            name: "payment_owner_user_id",
            schema: "public",
            table: "contracts");
    }
}
