using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Api.Persistence;

#nullable disable

namespace Qtkd.Api.Migrations;

/// <summary>
/// TASK-113 (PB-39): Bổ sung composite index tối ưu truy vấn danh sách hợp đồng,
/// job chuyển trạng thái hằng ngày và tra cứu bảng giá theo hợp đồng/nhóm dịch vụ/thời gian hiệu lực.
/// </summary>
[DbContext(typeof(QtkdDbContext))]
[Migration("20261228230000_AddTask113PerformanceIndexes")]
public partial class AddTask113PerformanceIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE INDEX IF NOT EXISTS ix_contracts_status_effective_dates
                ON public.contracts (status, effective_from, effective_to);

            CREATE INDEX IF NOT EXISTS ix_contracts_status_created_at
                ON public.contracts (status, created_at);

            CREATE INDEX IF NOT EXISTS ix_price_lists_contract_service_status_dates
                ON public.price_lists (contract_id, service_category, status, valid_from, valid_to);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP INDEX IF EXISTS public.ix_price_lists_contract_service_status_dates;
            DROP INDEX IF EXISTS public.ix_contracts_status_created_at;
            DROP INDEX IF EXISTS public.ix_contracts_status_effective_dates;
            """);
    }
}
