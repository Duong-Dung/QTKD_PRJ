using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qtkd.Api.Migrations;

public partial class RemovePriceListRevisionRequestedStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM public.price_lists
                    WHERE status = 'RevisionRequested'
                ) THEN
                    RAISE EXCEPTION 'Cannot remove RevisionRequested from ck_price_lists_status: existing price lists still have status RevisionRequested.';
                END IF;
            END $$;

            ALTER TABLE public.price_lists
            DROP CONSTRAINT IF EXISTS ck_price_lists_status;

            ALTER TABLE public.price_lists
            ADD CONSTRAINT ck_price_lists_status
            CHECK (status IN ('Draft', 'Submitted', 'Approved', 'Rejected', 'Effective', 'Superseded', 'Expired'));
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE public.price_lists
            DROP CONSTRAINT IF EXISTS ck_price_lists_status;

            ALTER TABLE public.price_lists
            ADD CONSTRAINT ck_price_lists_status
            CHECK (status IN ('Draft', 'Submitted', 'Approved', 'Rejected', 'Effective', 'Superseded', 'Expired', 'RevisionRequested'));
            """);
    }
}
