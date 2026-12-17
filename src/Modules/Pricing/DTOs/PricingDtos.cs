using Qtkd.Modules.Pricing.Entities;

namespace Qtkd.Modules.Pricing.DTOs;

public sealed record ServiceCatalogItemDto(
    Guid Id,
    string Code,
    string Name,
    string ServiceCategory,
    string DefaultUnit);

public sealed record UnitOfMeasureDto(
    Guid Id,
    string Code,
    string Name);

public sealed record PricingCatalogDto(
    IReadOnlyList<ServiceCatalogItemDto> Services,
    IReadOnlyList<UnitOfMeasureDto> Units);

public sealed record PriceItemRequest(
    string ServiceCode,
    string? Unit,
    decimal UnitPrice);

public sealed record CreatePriceListRequest(
    Guid ContractId,
    string? Code,
    string Name,
    string ServiceCategory,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    IReadOnlyList<PriceItemRequest> Items);

public sealed record UpdatePriceListRequest(
    string Name,
    string ServiceCategory,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    IReadOnlyList<PriceItemRequest> Items);

public sealed record CreatePriceListVersionRequest(
    string? Name,
    DateOnly? ValidFrom,
    DateOnly? ValidTo,
    IReadOnlyList<PriceItemRequest>? Items);

public sealed record RejectPriceListRequest(string Reason);

public sealed record GetPriceListsQuery(
    Guid? ContractId = null,
    PriceListStatus? Status = null,
    string? Keyword = null,
    int PageIndex = 1,
    int PageSize = 20);

public sealed record PriceItemDto(
    Guid Id,
    string ServiceCode,
    string ServiceName,
    string Unit,
    decimal UnitPrice);

public sealed record PriceListDto(
    Guid Id,
    string Code,
    string Name,
    Guid? CustomerId,
    Guid ContractId,
    string ServiceCategory,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    int Version,
    Guid VersionGroupId,
    Guid? PreviousVersionId,
    PriceListStatus Status,
    string StatusName,
    bool IsUsed,
    string? RejectReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<PriceItemDto> Items);

public sealed record PriceListOverlapResult(
    bool HasOverlap,
    string? Message,
    IReadOnlyList<PriceListDto> ConflictingPriceLists);
