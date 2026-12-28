using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Modules.Payments.Persistence;

#nullable disable

namespace Qtkd.Modules.Payments.Migrations;

/// <summary>
/// TASK-113 (PB-39): Bổ sung composite index tối ưu truy vấn danh sách bảng thanh toán theo trạng thái và hợp đồng.
/// </summary>
[DbContext(typeof(PaymentsDbContext))]
[Migration("20261228230100_AddPaymentsPerformanceIndexes")]
public partial class AddPaymentsPerformanceIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE INDEX IF NOT EXISTS ix_payment_statements_status_created_at
                ON payments.payment_statements (status, created_at);

            CREATE INDEX IF NOT EXISTS ix_payment_statements_contract_id_created_at
                ON payments.payment_statements (contract_id, created_at);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP INDEX IF EXISTS payments.ix_payment_statements_contract_id_created_at;
            DROP INDEX IF EXISTS payments.ix_payment_statements_status_created_at;
            """);
    }
}
