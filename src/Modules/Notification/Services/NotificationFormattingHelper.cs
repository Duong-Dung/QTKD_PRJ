namespace Qtkd.Modules.Notification.Services;

internal static class NotificationFormattingHelper
{
    public static string GetEntityLabel(string? entityType)
    {
        if (string.IsNullOrWhiteSpace(entityType))
        {
            return "Hồ sơ";
        }

        return entityType.Trim() switch
        {
            var s when s.Equals("Contract", StringComparison.OrdinalIgnoreCase) => "Hợp đồng",
            var s when s.Equals("Addendum", StringComparison.OrdinalIgnoreCase) => "Phụ lục hợp đồng",
            var s when s.Equals("PriceList", StringComparison.OrdinalIgnoreCase) => "Bảng giá",
            var s when s.Equals("PaymentStatement", StringComparison.OrdinalIgnoreCase) => "Bảng thanh toán",
            _ => "Hồ sơ"
        };
    }

    public static string BuildDocumentDisplay(string? entityType, string? documentCode, Guid? entityId)
    {
        var label = GetEntityLabel(entityType);
        if (!string.IsNullOrWhiteSpace(documentCode))
        {
            return $"{label} {documentCode.Trim()}";
        }

        return entityId.HasValue && entityId.Value != Guid.Empty
            ? $"{label} #{entityId.Value.ToString("N")[..8].ToUpperInvariant()}"
            : label;
    }

    public static string BuildActionUrl(string? entityType, Guid? entityId, Guid? contractId = null)
    {
        if (string.IsNullOrWhiteSpace(entityType))
        {
            return "/workflow/inbox";
        }

        var normalized = entityType.Trim();
        if (normalized.Equals("Contract", StringComparison.OrdinalIgnoreCase))
        {
            return entityId.HasValue && entityId.Value != Guid.Empty
                ? $"/contracts/{entityId.Value}"
                : "/contracts";
        }

        if (normalized.Equals("Addendum", StringComparison.OrdinalIgnoreCase))
        {
            return contractId.HasValue && contractId.Value != Guid.Empty
                ? $"/contracts/{contractId.Value}"
                : "/contracts";
        }

        if (normalized.Equals("PriceList", StringComparison.OrdinalIgnoreCase))
        {
            return entityId.HasValue && entityId.Value != Guid.Empty
                ? $"/pricing/{entityId.Value}"
                : "/pricing";
        }

        if (normalized.Equals("PaymentStatement", StringComparison.OrdinalIgnoreCase))
        {
            return entityId.HasValue && entityId.Value != Guid.Empty
                ? $"/payments/{entityId.Value}"
                : "/payments";
        }

        return "/workflow/inbox";
    }

    public static string Truncate(string value, int maxLength)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    public static string? TruncateNullable(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
