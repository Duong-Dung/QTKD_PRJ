using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.DTOs;

public sealed record ServiceCategoryDto(
    Guid Id,
    string Code,
    string Name,
    string? Description);

public sealed record ServiceCatalogItemDto(
    Guid Id,
    string Code,
    string Name,
    Guid ServiceCategoryId,
    string ServiceCategoryCode,
    string ServiceCategoryName,
    Guid UnitOfMeasureId,
    string DefaultUnit,
    decimal DefaultUnitPrice,
    decimal VatRate);

public sealed record UnitOfMeasureDto(
    Guid Id,
    string Code,
    string Name,
    string? Symbol);

public sealed record PricingCatalogDto(
    IReadOnlyList<ServiceCategoryDto> Categories,
    IReadOnlyList<ServiceCatalogItemDto> Services,
    IReadOnlyList<UnitOfMeasureDto> Units);

public sealed record PriceItemRequest(
    string ServiceCode,
    string? Unit,
    decimal UnitPrice,
    decimal? VatRate = null,
    decimal? MinQuantity = null,
    string? Note = null);

public sealed record CreatePriceListRequest(
    Guid ContractId,
    string? Code,
    string Name,
    string ServiceCategory,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    IReadOnlyList<PriceItemRequest> Items,
    string? Description = null);

public sealed record UpdatePriceListRequest(
    string Name,
    string ServiceCategory,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    IReadOnlyList<PriceItemRequest> Items,
    string? Description = null);

public sealed record CreatePriceListVersionRequest(
    string? Name,
    DateOnly? ValidFrom,
    DateOnly? ValidTo,
    IReadOnlyList<PriceItemRequest>? Items,
    string? Description = null);

public sealed record RejectPriceListRequest(string Reason);

public sealed record GetPriceListsQuery(
    Guid? ContractId = null,
    PriceListStatus? Status = null,
    string? Keyword = null,
    int PageIndex = 1,
    int PageSize = 20);

public sealed record PriceItemDto(
    Guid Id,
    Guid? ServiceCatalogItemId,
    Guid? UnitOfMeasureId,
    string ServiceCode,
    string ServiceName,
    string Unit,
    decimal UnitPrice,
    decimal VatRate,
    decimal? MinQuantity,
    string? Note);

public sealed record PriceListDto(
    Guid Id,
    string Code,
    string Name,
    Guid? CustomerId,
    Guid ContractId,
    Guid? ServiceCategoryId,
    string ServiceCategory,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    string Currency,
    int Version,
    Guid? PreviousVersionId,
    PriceListStatus Status,
    string StatusName,
    bool IsUsed,
    string? Description,
    string? RejectionReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<PriceItemDto> Items);

public sealed record PriceListOverlapResult(
    bool HasOverlap,
    string? Message,
    IReadOnlyList<PriceListDto> ConflictingPriceLists);
