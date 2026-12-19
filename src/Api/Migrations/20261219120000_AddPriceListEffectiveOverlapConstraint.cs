using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qtkd.Api.Migrations;

public partial class AddPriceListEffectiveOverlapConstraint : Migration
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
                    FROM public.price_lists first_list
                    JOIN public.price_lists second_list
                      ON first_list.id < second_list.id
                     AND first_list.contract_id = second_list.contract_id
                     AND lower(first_list.service_category) = lower(second_list.service_category)
                     AND daterange(first_list.valid_from, first_list.valid_to, '[]')
                         && daterange(second_list.valid_from, second_list.valid_to, '[]')
                    WHERE first_list.status = 'Effective'
                      AND second_list.status = 'Effective'
                ) THEN
                    RAISE EXCEPTION 'Cannot add effective price-list overlap constraint: existing Effective price lists overlap for the same contract and service category.';
                END IF;
            END $$;

            ALTER TABLE public.price_lists
            ADD CONSTRAINT ex_price_lists_effective_no_overlap
            EXCLUDE USING gist (
                contract_id WITH =,
                (lower(service_category)) WITH =,
                (daterange(valid_from, valid_to, '[]')) WITH &&
            )
            WHERE (status = 'Effective')
            DEFERRABLE INITIALLY DEFERRED;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            "ALTER TABLE public.price_lists DROP CONSTRAINT IF EXISTS ex_price_lists_effective_no_overlap;");
    }
}
