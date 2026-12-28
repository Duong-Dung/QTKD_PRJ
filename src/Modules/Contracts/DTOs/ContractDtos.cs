using Qtkd.Modules.Contracts.Entities;

namespace Qtkd.Modules.Contracts.DTOs;

/// <summary>
/// DTO yêu cầu khởi tạo hợp đồng nháp (TASK-27 - CTR-01)
/// </summary>
public class CreateContractRequest
{
    /// <summary>
    /// Mã hợp đồng (Tùy chọn. Nếu để trống hệ thống tự sinh theo quy tắc HD-{YYYY}-{NNNN}).
    /// Giao diện không cho người dùng nhập mã; client nên để trống để hệ thống cấp mã.
    /// </summary>
    public string? Code { get; set; }

    /// <summary>
    /// Mã định danh khách hàng (Bắt buộc, phải tồn tại và đang ở trạng thái Active)
    /// </summary>
    public Guid CustomerId { get; set; }

    /// <summary>
    /// Tiêu đề hoặc trích yếu hợp đồng
    /// </summary>
    public string Title { get; set; } = string.Empty;
    public string? ContractType { get; set; }

    /// <summary>
    /// Ngày bắt đầu có hiệu lực
    /// </summary>
    public DateOnly EffectiveFrom { get; set; }

    /// <summary>
    /// Ngày kết thúc hiệu lực (Phải lớn hơn EffectiveFrom)
    /// </summary>
    public DateOnly EffectiveTo { get; set; }

    /// <summary>
    /// Giá trị hợp đồng (VND hoặc ngoại tệ, >= 0)
    /// </summary>
    public decimal ContractValue { get; set; }

    /// <summary>
    /// Đơn vị tiền tệ (mặc định VND)
    /// </summary>
    public string Currency { get; set; } = "VND";

    /// <summary>
    /// Điều khoản thanh toán
    /// </summary>
    public string? PaymentTerms { get; set; }

    /// <summary>
    /// Điều khoản dịch vụ
    /// </summary>
    public string? ServiceTerms { get; set; }

    /// <summary>
    /// Người phụ trách hợp đồng (Tùy chọn)
    /// </summary>
    public Guid? OwnerUserId { get; set; }
}

/// <summary>
/// DTO phản hồi thông tin hợp đồng
/// </summary>
public class ContractDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerCode { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? ContractType { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly EffectiveTo { get; set; }
    public decimal ContractValue { get; set; }
    public string Currency { get; set; } = "VND";
    public string? PaymentTerms { get; set; }
    public string? ServiceTerms { get; set; }
    public ContractStatus Status { get; set; }
    public string StatusName => Status.ToString();
    public Guid OwnerUserId { get; set; }
    public Guid? PaymentOwnerUserId { get; set; }
    public string? PaymentOwnerName { get; set; }
    public string? PaymentOwnerUsername { get; set; }
    public Guid? RevisionOfContractId { get; set; }
    public string? CancelledReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? ExtendedReason { get; set; }
    public DateTimeOffset? ExtendedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }
}
/// <summary>
/// TASK-31: Điều kiện tra cứu và phân trang hợp đồng.
/// </summary>
public class GetContractsQuery
{
    /// <summary>Tìm trong mã hợp đồng hoặc tiêu đề (không phân biệt hoa/thường).</summary>
    public string? Keyword { get; set; }
    public ContractStatus? Status { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? OwnerUserId { get; set; }
    public DateOnly? EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 10;
}

/// <summary>
/// DTO yêu cầu cập nhật hợp đồng khi đang ở Draft hoặc RevisionRequested (TASK-61 - CTR-01).
/// </summary>
public class UpdateContractRequest
{
    public string Title { get; set; } = string.Empty;
    public string? ContractType { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly EffectiveTo { get; set; }
    public decimal ContractValue { get; set; }
    public string Currency { get; set; } = "VND";
    public string? PaymentTerms { get; set; }
    public string? ServiceTerms { get; set; }
    public Guid? OwnerUserId { get; set; }
}

/// <summary>
/// DTO yêu cầu gia hạn hợp đồng (TASK-105 - CTR-05/CTR-06).
/// </summary>
public class ExtendContractRequest
{
    public DateOnly NewEffectiveTo { get; set; }
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// DTO yêu cầu hủy hợp đồng có lý do bắt buộc (TASK-105 - CTR-06).
/// </summary>
public class CancelContractRequest
{
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// DTO gửi trình duyệt hợp đồng / phụ lục (TASK-47).
/// </summary>
public class SubmitContractRequest
{
    public string? Comment { get; set; }
    public Guid? ActorUserId { get; set; }
}

/// <summary>
/// Kết quả gửi trình duyệt hợp đồng kèm thông tin phiên Workflow (TASK-47).
/// </summary>
public class ContractSubmitResultDto
{
    public ContractDto Contract { get; set; } = null!;
    public Guid WorkflowInstanceId { get; set; }
    public int CurrentStepOrder { get; set; }
    public Guid CurrentAssigneeUserId { get; set; }
    public bool IsIdempotentReplay { get; set; }
}

public class CreateAddendumPriceItemRequest
{
    public string ServiceCode { get; set; } = string.Empty;
    public string? ServiceName { get; set; }
    public string? Unit { get; set; }
    public decimal NewUnitPrice { get; set; }
}

public class AddendumPriceItemDto
{
    public Guid Id { get; set; }
    public string ServiceCode { get; set; } = string.Empty;
    public string ServiceName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal NewUnitPrice { get; set; }
}

/// <summary>
/// DTO tạo phụ lục hợp đồng (TASK-64 - CTR-07).
/// </summary>
public class CreateAddendumRequest
{
    public AddendumChangeType ChangeType { get; set; }
    public string? Description { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? NewEffectiveTo { get; set; }
    public string? NewPaymentTerms { get; set; }
    public Guid? OwnerUserId { get; set; }
    public List<CreateAddendumPriceItemRequest>? PriceItems { get; set; }
}

/// <summary>
/// DTO cập nhật phụ lục hợp đồng khi ở trạng thái Draft hoặc RevisionRequested (TASK-64).
/// </summary>
public class UpdateAddendumRequest
{
    public AddendumChangeType ChangeType { get; set; }
    public string? Description { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? NewEffectiveTo { get; set; }
    public string? NewPaymentTerms { get; set; }
    public List<CreateAddendumPriceItemRequest>? PriceItems { get; set; }
}

/// <summary>
/// DTO phản hồi thông tin phụ lục hợp đồng (TASK-64).
/// </summary>
public class ContractAddendumDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public Guid ContractId { get; set; }
    public Guid OwnerUserId { get; set; }
    public AddendumChangeType ChangeType { get; set; }
    public string ChangeTypeName => ChangeType.ToString();
    public string? Description { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? NewEffectiveTo { get; set; }
    public string? NewPaymentTerms { get; set; }
    public ContractStatus Status { get; set; }
    public string StatusName => Status.ToString();
    public bool IsApplied { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public List<AddendumPriceItemDto> PriceItems { get; set; } = [];
}

/// <summary>
/// Điều khoản hiệu lực tổng hợp của hợp đồng sau khi áp dụng các phụ lục nối tiếp (TASK-66).
/// </summary>
public class EffectiveContractTermsDto
{
    public Guid ContractId { get; set; }
    public string ContractCode { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly EffectiveTo { get; set; }
    public string? PaymentTerms { get; set; }
    public string? ServiceTerms { get; set; }
    public IReadOnlyList<string> PriceChangeNotes { get; set; } = [];
    public IReadOnlyList<string> AppliedAddendumCodes { get; set; } = [];
    public IReadOnlyList<ContractAddendumDto> AppliedAddenda { get; set; } = [];
}
