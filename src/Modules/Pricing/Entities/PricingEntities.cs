using Qtkd.BuildingBlocks.Common;

namespace Qtkd.Modules.Pricing.Entities;

public enum PriceListStatus
{
    Draft = 1,
    Submitted = 2,
    Approved = 3,
    Rejected = 4,
    Effective = 5,
    Superseded = 6,
    Expired = 7,
    RevisionRequested = 8
}

/// <summary>
/// Phạm vi áp dụng bảng giá theo quy tắc PRC-01 (Khách hàng, Hợp đồng, hoặc Nhóm dịch vụ).
/// </summary>
public enum PriceListScope
{
    Customer = 1,
    Contract = 2,
    ServiceCategory = 3
}

/// <summary>
/// Nhóm / loại dịch vụ logistics (Bốc xếp cảng, Vận chuyển, Kho bãi, Hải quan...).
/// </summary>
public class ServiceCategory : AuditableEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int DisplayOrder { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<ServiceCatalogItem> Services { get; set; } = new List<ServiceCatalogItem>();
    public ICollection<PriceList> PriceLists { get; set; } = new List<PriceList>();
}

/// <summary>
/// Đơn vị tính chuẩn của dịch vụ và sản lượng (container, tấn, chuyến, ngày lưu kho...).
/// </summary>
public class UnitOfMeasure : AuditableEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Symbol { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<ServiceCatalogItem> Services { get; set; } = new List<ServiceCatalogItem>();
    public ICollection<PriceItem> PriceItems { get; set; } = new List<PriceItem>();
}

/// <summary>
/// Danh mục dịch vụ chuẩn làm gốc cho bảng giá (PRC-01) và ghi nhận sản lượng/thanh toán.
/// </summary>
public class ServiceCatalogItem : AuditableEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public Guid ServiceCategoryId { get; set; }
    public Guid UnitOfMeasureId { get; set; }
    public string DefaultUnit { get; set; } = string.Empty;
    public decimal DefaultUnitPrice { get; set; }
    public decimal VatRate { get; set; } = 0.10m;
    public bool IsRequiredForBilling { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    public ServiceCategory? ServiceCategory { get; set; }
    public UnitOfMeasure? UnitOfMeasure { get; set; }
    public ICollection<PriceItem> PriceItems { get; set; } = new List<PriceItem>();
}

/// <summary>
/// Bảng giá dịch vụ gắn bắt buộc với hợp đồng và thời gian hiệu lực (PRC-01..05).
/// </summary>
public class PriceList : AuditableEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public PriceListScope Scope { get; set; } = PriceListScope.Contract;
    public Guid? CustomerId { get; set; }
    public Guid ContractId { get; set; }
    public Guid? ServiceCategoryId { get; set; }
    public string ServiceCategory { get; set; } = string.Empty;
    public DateOnly ValidFrom { get; set; }
    public DateOnly ValidTo { get; set; }
    public string Currency { get; set; } = "VND";
    public int Version { get; set; } = 1;
    public Guid? PreviousVersionId { get; set; }
    public PriceListStatus Status { get; set; } = PriceListStatus.Draft;

    /// <summary>
    /// Đánh dấu bảng giá đã được dùng để tính thanh toán (PRC-05: không cho sửa, phải sinh version mới).
    /// </summary>
    public bool IsUsed { get; set; }
    public string? Description { get; set; }
    public string? RejectionReason { get; set; }

    public ServiceCategory? Category { get; set; }
    public PriceList? PreviousVersion { get; set; }
    public ICollection<PriceList> NextVersions { get; set; } = new List<PriceList>();
    public ICollection<PriceItem> Items { get; set; } = new List<PriceItem>();
}

/// <summary>
/// Dòng đơn giá chi tiết theo dịch vụ và đơn vị tính trong một bảng giá.
/// </summary>
public class PriceItem : BaseEntity
{
    public Guid PriceListId { get; set; }
    public Guid? ServiceCatalogItemId { get; set; }
    public Guid? UnitOfMeasureId { get; set; }

    public string ServiceCode { get; set; } = string.Empty;
    public string ServiceName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty; // container, tấn, chuyến, ngày lưu kho
    public decimal UnitPrice { get; set; }
    public decimal VatRate { get; set; } = 0.10m;
    public decimal? MinQuantity { get; set; }
    public string? Note { get; set; }

    public PriceList? PriceList { get; set; }
    public ServiceCatalogItem? ServiceCatalogItem { get; set; }
    public UnitOfMeasure? UnitOfMeasure { get; set; }
}
