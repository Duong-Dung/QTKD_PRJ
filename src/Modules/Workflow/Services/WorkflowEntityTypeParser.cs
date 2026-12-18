using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.Modules.Workflow.Services;

internal static class WorkflowEntityTypeParser
{
    public static WorkflowEntityType Parse(string rawEntityType)
    {
        if (string.IsNullOrWhiteSpace(rawEntityType))
        {
            throw new ValidationAppException("entityType", "Loại hồ sơ không được để trống.");
        }

        var normalized = rawEntityType.Trim().Replace("-", string.Empty).Replace("_", string.Empty).ToLowerInvariant();
        return normalized switch
        {
            "contract" or "contracts" or "hopdong" => WorkflowEntityType.Contract,
            "addendum" or "addenda" or "phuluc" => WorkflowEntityType.Addendum,
            "pricelist" or "pricelists" or "pricing" or "banggia" => WorkflowEntityType.PriceList,
            "paymentstatement" or "paymentstatements" or "payment" or "payments" or "thanhtoan" => WorkflowEntityType.PaymentStatement,
            _ => throw new ValidationAppException(
                "entityType",
                $"Loại hồ sơ '{rawEntityType}' không hợp lệ. Giá trị hỗ trợ: Contract, Addendum, PriceList, PaymentStatement.")
        };
    }
}
