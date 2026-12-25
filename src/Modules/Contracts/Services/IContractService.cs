using Qtkd.Modules.Contracts.DTOs;
using Qtkd.BuildingBlocks.Common;

namespace Qtkd.Modules.Contracts.Services;

public interface IContractService
{
    /// <summary>
    /// Khởi tạo hợp đồng mới ở trạng thái Draft (TASK-27 - CTR-01)
    /// </summary>
    Task<ContractDto> CreateDraftAsync(CreateContractRequest request, CancellationToken ct = default);

    /// <summary>Tra cứu hợp đồng có lọc và phân trang (TASK-31).</summary>
    Task<PagedResult<ContractDto>> GetPagedAsync(GetContractsQuery query, CancellationToken ct = default);

    /// <summary>
    /// Tra cứu chi tiết hợp đồng theo ID
    /// </summary>
    Task<ContractDto> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Cập nhật thông tin hợp đồng theo quy tắc trạng thái (TASK-61 - CTR-01, CTR-04, CTR-07)
    /// </summary>
    Task<ContractDto> UpdateAsync(
        Guid id,
        UpdateContractRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);

    /// <summary>
    /// Xóa hợp đồng nháp theo quy tắc trạng thái (TASK-61 - CTR-01, CTR-06)
    /// </summary>
    Task DeleteAsync(
        Guid id,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);

    /// <summary>
    /// Gửi trình duyệt hợp đồng sau khi kiểm tra điều kiện CTR-02 và gọi Workflow (TASK-47 - CTR-02, CTR-03)
    /// </summary>
    Task<ContractSubmitResultDto> SubmitAsync(
        Guid id,
        SubmitContractRequest? request = null,
        Guid? actorUserId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);

    /// <summary>
    /// Gia hạn thời hạn hiệu lực hợp đồng (TASK-105).
    /// </summary>
    Task<ContractDto> ExtendAsync(
        Guid id,
        ExtendContractRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);

    /// <summary>
    /// Hủy hợp đồng với lý do bắt buộc (TASK-105 - CTR-06).
    /// </summary>
    Task<ContractDto> CancelAsync(
        Guid id,
        CancelContractRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);
}