using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Modules.Payments.Persistence;

#nullable disable

namespace Qtkd.Modules.Payments.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261225100000_AddPaymentAdjustmentSupport")]
public partial class AddPaymentAdjustmentSupport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE payments.payment_statements
            ADD COLUMN IF NOT EXISTS adjustment_reason character varying(1000) NULL;

            DROP INDEX IF EXISTS payments.ix_payment_statements_active_contract_period;

            CREATE UNIQUE INDEX IF NOT EXISTS ix_payment_statements_active_contract_period
            ON payments.payment_statements (contract_id, period_id)
            WHERE status <> 'Cancelled' AND is_adjustment = false;

            CREATE INDEX IF NOT EXISTS ix_payment_statements_original_statement_id
            ON payments.payment_statements (original_statement_id);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP INDEX IF EXISTS payments.ix_payment_statements_original_statement_id;
            DROP INDEX IF EXISTS payments.ix_payment_statements_active_contract_period;

            CREATE UNIQUE INDEX IF NOT EXISTS ix_payment_statements_active_contract_period
            ON payments.payment_statements (contract_id, period_id)
            WHERE status <> 'Cancelled';

            ALTER TABLE payments.payment_statements
            DROP COLUMN IF EXISTS adjustment_reason;
            """);
    }
}
