using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Payments.Entities;

namespace Qtkd.Modules.Payments.Services;

public sealed record PaymentCalculationResult(
    IReadOnlyList<PaymentLine> Lines,
    decimal TotalAmount,
    decimal VatAmount,
    decimal GrandTotal,
    IReadOnlyCollection<Guid> UsedPriceListIds);

/// <summary>
/// TASK-88: Bộ tính bảng thanh toán từ sản lượng thuộc kỳ đã chốt và đơn giá hiệu lực tại ngày phát sinh.
/// </summary>
public sealed class PaymentCalculator
{
    public const decimal StandardVatRate = 0.10m;

    public PaymentCalculationResult Calculate(
        IReadOnlyList<ProductionBillingRecordDto> records,
        IReadOnlyList<EffectivePriceItemDto> effectivePrices,
        IReadOnlyList<RequiredBillingServiceDto>? requiredServices = null)
    {
        if (effectivePrices is null || effectivePrices.Count == 0)
        {
            throw new ConflictException("Hợp đồng chưa có bảng giá đang hiệu lực trong kỳ để lập bảng thanh toán (PAY-01).");
        }

        if (records is null || records.Count == 0)
        {
            throw new ConflictException("Kỳ đã chốt chưa có bản ghi sản lượng nào để lập bảng thanh toán (PAY-02).");
        }

        var usedPriceListIds = new HashSet<Guid>();
        var grouped = new Dictionary<(string ServiceCode, decimal UnitPrice), (string ServiceName, string Unit, decimal Quantity)>();

        foreach (var record in records)
        {
            if (record.Quantity < 0)
            {
                throw new ValidationAppException("Quantity", $"Sản lượng dịch vụ '{record.ServiceCode}' ngày {record.OccurredOn:dd/MM/yyyy} không được âm (PAY-04).");
            }

            var matchedPrice = ResolveEffectivePrice(record, effectivePrices);
            if (matchedPrice is null)
            {
                throw new ConflictException(
                    $"Không tìm thấy đơn giá hiệu lực cho dịch vụ '{record.ServiceCode}' vào ngày {record.OccurredOn:dd/MM/yyyy} (PAY-01).");
            }

            if (matchedPrice.UnitPrice < 0)
            {
                throw new ValidationAppException("UnitPrice", $"Đơn giá dịch vụ '{matchedPrice.ServiceCode}' không được âm (PAY-04).");
            }

            usedPriceListIds.Add(matchedPrice.PriceListId);

            var normalizedCode = matchedPrice.ServiceCode.Trim().ToUpperInvariant();
            var key = (normalizedCode, matchedPrice.UnitPrice);

            if (grouped.TryGetValue(key, out var existing))
            {
                grouped[key] = (existing.ServiceName, existing.Unit, existing.Quantity + record.Quantity);
            }
            else
            {
                var unit = string.IsNullOrWhiteSpace(matchedPrice.Unit) ? record.Unit : matchedPrice.Unit;
                grouped[key] = (matchedPrice.ServiceName, unit, record.Quantity);
            }
        }

        var lines = grouped
            .OrderBy(kv => kv.Key.ServiceCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(kv => kv.Key.UnitPrice)
            .Select(kv =>
            {
                var amount = RoundToTenDong(kv.Key.UnitPrice * kv.Value.Quantity);
                var lineVat = RoundToTenDong(amount * StandardVatRate);
                return new PaymentLine
                {
                    Id = Guid.CreateVersion7(),
                    ServiceCode = kv.Key.ServiceCode,
                    ServiceName = kv.Value.ServiceName,
                    Unit = kv.Value.Unit,
                    UnitPrice = kv.Key.UnitPrice,
                    Quantity = kv.Value.Quantity,
                    Amount = amount,
                    VatRate = StandardVatRate,
                    VatAmount = lineVat,
                    LineTotal = amount + lineVat
                };
            })
            .ToList();

        ValidateCalculatedResult(lines, requiredServices, out var totalAmount, out var vatAmount, out var grandTotal);

        return new PaymentCalculationResult(lines, totalAmount, vatAmount, grandTotal, usedPriceListIds);
    }

    public static void ValidateCalculatedResult(
        IReadOnlyList<PaymentLine> lines,
        IReadOnlyList<RequiredBillingServiceDto>? requiredServices,
        out decimal totalAmount,
        out decimal vatAmount,
        out decimal grandTotal)
    {
        if (lines.Count == 0)
        {
            throw new ValidationAppException("Lines", "Bảng thanh toán phải có ít nhất 1 dòng dịch vụ (PAY-04).");
        }

        if (lines.Any(l => l.Amount < 0 || l.UnitPrice < 0 || l.Quantity < 0))
        {
            throw new ValidationAppException("GrandTotal", "Giá trị dòng thanh toán không được âm (PAY-04).");
        }

        totalAmount = lines.Sum(l => l.Amount);
        vatAmount = RoundToTenDong(totalAmount * StandardVatRate);
        grandTotal = totalAmount + vatAmount;

        if (totalAmount < 0 || vatAmount < 0 || grandTotal < 0)
        {
            throw new ValidationAppException("GrandTotal", "Tổng tiền bảng thanh toán không được âm (PAY-04).");
        }

        if (requiredServices is { Count: > 0 })
        {
            var presentCodes = lines
                .Select(l => l.ServiceCode.Trim().ToUpperInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missing = requiredServices
                .Where(req => !presentCodes.Contains(req.ServiceCode.Trim().ToUpperInvariant()))
                .Select(req => $"{req.ServiceCode} ({req.ServiceName})")
                .ToList();

            if (missing.Count > 0)
            {
                throw new ValidationAppException(
                    "Lines",
                    $"Thiếu dòng dịch vụ bắt buộc khi lập bảng thanh toán: {string.Join(", ", missing)} (PAY-04).");
            }
        }
    }

    public static decimal RoundToTenDong(decimal value)
    {
        return Math.Round(value / 10m, 0, MidpointRounding.AwayFromZero) * 10m;
    }

    private static EffectivePriceItemDto? ResolveEffectivePrice(
        ProductionBillingRecordDto record,
        IReadOnlyList<EffectivePriceItemDto> effectivePrices)
    {
        return effectivePrices
            .Where(p =>
                p.ValidFrom <= record.OccurredOn
                && record.OccurredOn <= p.ValidTo
                && ((p.ServiceCatalogItemId.HasValue
                        && record.ServiceCatalogItemId != Guid.Empty
                        && p.ServiceCatalogItemId.Value == record.ServiceCatalogItemId)
                    || string.Equals(p.ServiceCode.Trim(), record.ServiceCode.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.UnitOfMeasureId.HasValue && p.UnitOfMeasureId.Value == record.UnitOfMeasureId)
            .ThenByDescending(p => p.Version)
            .FirstOrDefault();
    }
}
