using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Modules.Production.Persistence;

#nullable disable

namespace Qtkd.Modules.Production.Migrations;

[DbContext(typeof(ProductionDbContext))]
[Migration("20261219174500_HardenBillingPeriodsSchema")]
public partial class HardenBillingPeriodsSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");

        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM information_schema.columns
                    WHERE table_schema = 'production'
                      AND table_name = 'billing_periods'
                      AND column_name = 'created_by'
                      AND data_type <> 'uuid'
                ) THEN
                    ALTER TABLE production.billing_periods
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
                    WHERE table_schema = 'production'
                      AND table_name = 'billing_periods'
                      AND column_name = 'updated_by'
                      AND data_type <> 'uuid'
                ) THEN
                    ALTER TABLE production.billing_periods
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

                IF EXISTS (
                    SELECT 1
                    FROM information_schema.columns
                    WHERE table_schema = 'production'
                      AND table_name = 'production_records'
                      AND column_name = 'created_by'
                      AND data_type <> 'uuid'
                ) THEN
                    ALTER TABLE production.production_records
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
                    WHERE table_schema = 'production'
                      AND table_name = 'production_records'
                      AND column_name = 'updated_by'
                      AND data_type <> 'uuid'
                ) THEN
                    ALTER TABLE production.production_records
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

            ALTER TABLE production.billing_period_unlock_logs
            ADD COLUMN IF NOT EXISTS created_at timestamp with time zone NOT NULL DEFAULT now();

            ALTER TABLE production.billing_period_unlock_logs
            ADD COLUMN IF NOT EXISTS updated_at timestamp with time zone NULL;

            DO $$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1
                    FROM pg_constraint
                    WHERE conname = 'ck_billing_periods_status'
                ) THEN
                    ALTER TABLE production.billing_periods
                    ADD CONSTRAINT ck_billing_periods_status
                    CHECK (status IN ('Open', 'Closed'));
                END IF;

                IF NOT EXISTS (
                    SELECT 1
                    FROM pg_constraint
                    WHERE conname = 'ex_billing_periods_no_overlap'
                ) THEN
                    ALTER TABLE production.billing_periods
                    ADD CONSTRAINT ex_billing_periods_no_overlap
                    EXCLUDE USING gist (
                        contract_id WITH =,
                        daterange(from_date, to_date, '[]') WITH &&
                    );
                END IF;
            END $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            "ALTER TABLE production.billing_periods DROP CONSTRAINT IF EXISTS ck_billing_periods_status;");
    }
}
