using Qtkd.BuildingBlocks.Common;

namespace Qtkd.Modules.Contracts.Entities;

public enum ContractStatus
{
    Draft,
    Submitted,
    UnderReview,
    Approved,
    Active,
    Expired,
    Rejected,
    RevisionRequested,
    Cancelled
}

public enum AddendumChangeType
{
    PriceChange,
    ExtendTerm,
    PaymentTerms,
    AddService
}

public class Contract : AuditableEntity
{
    public string Code { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? ContractType { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly EffectiveTo { get; set; }
    public decimal ContractValue { get; set; }
    public string Currency { get; set; } = "VND";
    public string? PaymentTerms { get; set; }
    public string? ServiceTerms { get; set; }
    public ContractStatus Status { get; set; } = ContractStatus.Draft;
    public Guid OwnerUserId { get; set; }
    public Guid? PaymentOwnerUserId { get; set; }
    public Guid? RevisionOfContractId { get; set; }
    public string? CancelledReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? ExtendedReason { get; set; }
    public DateTimeOffset? ExtendedAt { get; set; }

    public Contract? RevisionOfContract { get; set; }
    public ICollection<Contract> Revisions { get; set; } = new List<Contract>();
    public ICollection<ContractAttachment> Attachments { get; set; } = new List<ContractAttachment>();
    public ICollection<ContractAddendum> Addenda { get; set; } = new List<ContractAddendum>();
}

public enum AnnotationStatus
{
    Open,
    Resolved
}

public class ContractAttachment : AuditableEntity
{
    public Guid ContractId { get; set; }
    public Guid? AddendumId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string StoragePath { get; set; } = string.Empty;
    public string? Checksum { get; set; }
    public bool IsMainDocument { get; set; }
    public int Version { get; set; } = 1;
    public Guid? PreviousAttachmentId { get; set; }
    public bool IsSuperseded { get; set; }
    public string? ChangeNote { get; set; }

    public Contract? Contract { get; set; }
    public ContractAddendum? Addendum { get; set; }
    public ContractAttachment? PreviousAttachment { get; set; }
    public ICollection<AttachmentAnnotation> Annotations { get; set; } = new List<AttachmentAnnotation>();
}

public class AttachmentAnnotation : AuditableEntity
{
    public Guid AttachmentId { get; set; }
    public Guid ContractId { get; set; }
    public Guid? AddendumId { get; set; }
    public Guid? WorkflowInstanceId { get; set; }
    public int PageNumber { get; set; } = 1;
    public decimal PosX { get; set; }
    public decimal PosY { get; set; }
    public decimal? Width { get; set; }
    public decimal? Height { get; set; }
    public string Content { get; set; } = string.Empty;
    public AnnotationStatus Status { get; set; } = AnnotationStatus.Open;
    public Guid AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public Guid? ResolvedByUserId { get; set; }
    public string? ResolvedByName { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    public ContractAttachment? Attachment { get; set; }
}

public class ContractAddendum : AuditableEntity
{
    public string Code { get; set; } = string.Empty;
    public Guid ContractId { get; set; }
    public Guid OwnerUserId { get; set; }
    public AddendumChangeType ChangeType { get; set; }
    public string? Description { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? NewEffectiveTo { get; set; }
    public string? NewPaymentTerms { get; set; }
    public ContractStatus Status { get; set; } = ContractStatus.Draft;
    public bool IsApplied { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }

    public Contract? Contract { get; set; }
    public ICollection<ContractAttachment> Attachments { get; set; } = new List<ContractAttachment>();
    public ICollection<ContractAddendumPriceItem> PriceItems { get; set; } = new List<ContractAddendumPriceItem>();
}

public class ContractAddendumPriceItem : BaseEntity
{
    public Guid AddendumId { get; set; }
    public string ServiceCode { get; set; } = string.Empty;
    public string ServiceName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal NewUnitPrice { get; set; }

    public ContractAddendum? Addendum { get; set; }
}
