using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Entities;

namespace Qtkd.Modules.Contracts.Domain;

/// <summary>
/// Quản lý chuyển trạng thái và ràng buộc sửa/xóa hợp đồng & phụ lục theo CTR-01..07.
/// </summary>
public static class ContractStateMachine
{
    private static readonly IReadOnlyDictionary<ContractStatus, ContractStatus[]> AllowedTransitions =
        new Dictionary<ContractStatus, ContractStatus[]>
        {
            [ContractStatus.Draft] = [ContractStatus.Submitted],
            [ContractStatus.RevisionRequested] = [ContractStatus.Submitted],
            [ContractStatus.Submitted] = [ContractStatus.UnderReview],
            [ContractStatus.UnderReview] = [ContractStatus.Approved, ContractStatus.Rejected, ContractStatus.RevisionRequested],
            [ContractStatus.Approved] = [ContractStatus.Active, ContractStatus.Expired, ContractStatus.Cancelled],
            [ContractStatus.Active] = [ContractStatus.Expired, ContractStatus.Cancelled],
            [ContractStatus.Rejected] = [],
            [ContractStatus.Expired] = [ContractStatus.Active],
            [ContractStatus.Cancelled] = []
        };

    public static bool CanEdit(ContractStatus status) =>
        status is ContractStatus.Draft or ContractStatus.RevisionRequested;

    public static bool CanDelete(ContractStatus status) =>
        status is ContractStatus.Draft;

    public static bool CanCreateAddendum(ContractStatus status) =>
        status is ContractStatus.Approved or ContractStatus.Active;

    public static bool CanSubmit(ContractStatus status) =>
        status is ContractStatus.Draft or ContractStatus.RevisionRequested;

    public static bool CanExtend(ContractStatus status) =>
        status is ContractStatus.Approved or ContractStatus.Active or ContractStatus.Expired;

    public static bool CanCancel(ContractStatus status) =>
        status is ContractStatus.Approved or ContractStatus.Active;

    public static bool CanTransition(ContractStatus from, ContractStatus to) =>
        AllowedTransitions.TryGetValue(from, out var targets) && targets.Contains(to);

    public static void EnsureCanEdit(ContractStatus status, string entityLabel = "Hợp đồng")
    {
        if (CanEdit(status))
        {
            return;
        }

        throw status switch
        {
            ContractStatus.Rejected => new ConflictException(
                $"{entityLabel} đã bị từ chối (Rejected) và đóng vĩnh viễn theo quy tắc CTR-04. Không thể chỉnh sửa hoặc gửi duyệt lại; vui lòng tạo hồ sơ mới."),
            ContractStatus.Approved or ContractStatus.Active => new ConflictException(
                $"{entityLabel} đang ở trạng thái {status} (CTR-07). Không được phép chỉnh sửa trực tiếp điều khoản hợp đồng; vui lòng tạo Phụ lục hợp đồng."),
            ContractStatus.Submitted or ContractStatus.UnderReview => new ConflictException(
                $"{entityLabel} đang ở trạng thái {status} trong quy trình phê duyệt, không thể chỉnh sửa trực tiếp (CTR-01)."),
            _ => new ConflictException(
                $"{entityLabel} đang ở trạng thái {status}, không thể chỉnh sửa (chỉ cho phép khi Draft hoặc RevisionRequested theo CTR-01).")
        };
    }

    public static void EnsureCanDelete(ContractStatus status, string entityLabel = "Hợp đồng")
    {
        if (CanDelete(status))
        {
            return;
        }

        if (status == ContractStatus.Active)
        {
            throw new ConflictException(
                $"Không thể xóa {entityLabel.ToLowerInvariant()} đang có hiệu lực (Active) theo quy tắc CTR-06.");
        }

        throw new ConflictException(
            $"Không thể xóa {entityLabel.ToLowerInvariant()} ở trạng thái {status}. Chỉ cho phép xóa {entityLabel.ToLowerInvariant()} ở trạng thái Draft (CTR-01, CTR-06).");
    }

    public static void EnsureCanSubmit(ContractStatus status, string entityLabel = "Hợp đồng")
    {
        if (CanSubmit(status))
        {
            return;
        }

        if (status == ContractStatus.Rejected)
        {
            throw new ConflictException(
                $"{entityLabel} đã bị từ chối (Rejected) theo quy tắc CTR-04 nên không thể gửi duyệt lại; vui lòng tạo hồ sơ mới.");
        }

        throw new ConflictException(
            $"Chỉ được gửi duyệt {entityLabel.ToLowerInvariant()} khi ở trạng thái Draft hoặc RevisionRequested (CTR-02). Trạng thái hiện tại: {status}.");
    }

    public static void EnsureCanCreateAddendum(ContractStatus contractStatus)
    {
        if (CanCreateAddendum(contractStatus))
        {
            return;
        }

        throw new ConflictException(
            $"Chỉ được tạo phụ lục cho hợp đồng ở trạng thái Approved hoặc Active (CTR-07). Trạng thái hiện tại của hợp đồng: {contractStatus}.");
    }

    public static void EnsureCanExtend(ContractStatus status)
    {
        if (CanExtend(status))
        {
            return;
        }

        throw new ConflictException(
            $"Chỉ được gia hạn hợp đồng ở trạng thái Approved, Active hoặc Expired. Trạng thái hiện tại: {status}.");
    }

    public static void EnsureCanCancel(ContractStatus status)
    {
        if (CanCancel(status))
        {
            return;
        }

        throw new ConflictException(
            $"Chỉ được hủy hợp đồng ở trạng thái Approved hoặc Active theo CTR-06. Trạng thái hiện tại: {status}.");
    }

    public static void EnsureCanTransition(ContractStatus from, ContractStatus to, string entityLabel = "Hợp đồng")
    {
        if (CanTransition(from, to))
        {
            return;
        }

        if (from == ContractStatus.Rejected)
        {
            throw new ConflictException(
                $"{entityLabel} đã bị từ chối (Rejected) theo quy tắc CTR-04, không thể chuyển sang {to}.");
        }

        if (from == ContractStatus.Draft && to == ContractStatus.Approved)
        {
            throw new ConflictException(
                $"{entityLabel} ở trạng thái Draft không thể chuyển thẳng sang Approved mà phải đi qua quy trình phê duyệt (CTR-03).");
        }

        throw new ConflictException(
            $"Không thể chuyển trạng thái {entityLabel.ToLowerInvariant()} từ {from} sang {to}.");
    }

    public static void Transition(Contract contract, ContractStatus targetStatus)
    {
        EnsureCanTransition(contract.Status, targetStatus);
        contract.Status = targetStatus;
        contract.UpdatedAt = DateTimeOffset.UtcNow;
    }

    public static void Transition(ContractAddendum addendum, ContractStatus targetStatus)
    {
        EnsureCanTransition(addendum.Status, targetStatus, "Phụ lục hợp đồng");
        addendum.Status = targetStatus;
        addendum.UpdatedAt = DateTimeOffset.UtcNow;
    }
}
