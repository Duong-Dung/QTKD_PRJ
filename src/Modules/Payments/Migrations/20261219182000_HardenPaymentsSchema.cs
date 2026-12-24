using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Modules.Payments.Persistence;

#nullable disable

namespace Qtkd.Modules.Payments.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261219182000_HardenPaymentsSchema")]
public partial class HardenPaymentsSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM information_schema.columns
                    WHERE table_schema = 'payments'
                      AND table_name = 'payment_statements'
                      AND column_name = 'created_by'
                      AND data_type <> 'uuid'
                ) THEN
                    ALTER TABLE payments.payment_statements
                    ALTER COLUMN created_by TYPE uuid
                    USING (
                        CASE
                            WHEN created_by IS NOT NULL
                             AND btrim(created_by) ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
                            THEN btrim(created_by)::uuid
                            ELSE NULL
                        END
                    );
                END IF;

                IF EXISTS (
                    SELECT 1
                    FROM information_schema.columns
                    WHERE table_schema = 'payments'
                      AND table_name = 'payment_statements'
                      AND column_name = 'updated_by'
                      AND data_type <> 'uuid'
                ) THEN
                    ALTER TABLE payments.payment_statements
                    ALTER COLUMN updated_by TYPE uuid
                    USING (
                        CASE
                            WHEN updated_by IS NOT NULL
                             AND btrim(updated_by) ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
                            THEN btrim(updated_by)::uuid
                            ELSE NULL
                        END
                    );
                END IF;
            END $$;

            ALTER TABLE payments.payment_lines
            ADD COLUMN IF NOT EXISTS created_at timestamp with time zone NOT NULL DEFAULT now();

            ALTER TABLE payments.payment_lines
            ADD COLUMN IF NOT EXISTS updated_at timestamp with time zone NULL;

            DO $$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1
                    FROM pg_constraint
                    WHERE conname = 'ck_payment_statements_status'
                ) THEN
                    ALTER TABLE payments.payment_statements
                    ADD CONSTRAINT ck_payment_statements_status
                    CHECK (status IN ('Draft', 'Calculated', 'Reconciled', 'Submitted', 'Approved', 'Rejected', 'RevisionRequested', 'Signing', 'Signed', 'Issued', 'Cancelled'));
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM pg_constraint
                    WHERE conname = 'ck_payment_statements_amounts'
                ) THEN
                    ALTER TABLE payments.payment_statements
                    ADD CONSTRAINT ck_payment_statements_amounts
                    CHECK (total_amount >= 0 AND vat_amount >= 0 AND grand_total >= 0);
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM pg_constraint
                    WHERE conname = 'ck_payment_lines_values'
                ) THEN
                    ALTER TABLE payments.payment_lines
                    ADD CONSTRAINT ck_payment_lines_values
                    CHECK (unit_price >= 0 AND quantity >= 0 AND amount >= 0 AND vat_rate >= 0 AND vat_rate <= 1 AND vat_amount >= 0 AND line_total >= 0);
                END IF;
            END $$;

            CREATE UNIQUE INDEX IF NOT EXISTS ix_payment_statements_active_contract_period
            ON payments.payment_statements (contract_id, period_id)
            WHERE status <> 'Cancelled';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE payments.payment_lines DROP CONSTRAINT IF EXISTS ck_payment_lines_values;
            ALTER TABLE payments.payment_statements DROP CONSTRAINT IF EXISTS ck_payment_statements_amounts;
            ALTER TABLE payments.payment_statements DROP CONSTRAINT IF EXISTS ck_payment_statements_status;
            """);
    }
}
