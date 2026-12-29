using System.Security.Cryptography;
using System.Text;

namespace Qtkd.Modules.ESign.Services;

public sealed class ESignOptions
{
    public const string SectionName = "ESign";

    public string WebhookSecret { get; set; } = "qtkd-esign-hmac-dev-secret-2026";
    public string ProviderName { get; set; } = "QTKD-ESign-Simulator";
    public string DefaultCallbackUrl { get; set; } = "/api/v1/esign/webhook";
}

/// <summary>
/// Tạo và xác thực chữ ký HMAC-SHA256 cho webhook callback (TASK-97).
/// Header chuẩn: <c>X-ESign-Signature: sha256=&lt;lowercase-hex&gt;</c>.
/// </summary>
public static class ESignHmacSigner
{
    public const string SignatureHeaderName = "X-ESign-Signature";
    private const string Prefix = "sha256=";

    public static string ComputeSignature(string rawBody, string secret)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var bodyBytes = Encoding.UTF8.GetBytes(rawBody);
        var hash = HMACSHA256.HashData(keyBytes, bodyBytes);
        return Prefix + Convert.ToHexStringLower(hash);
    }

    public static bool VerifySignature(string rawBody, string? signatureHeader, string secret)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || string.IsNullOrWhiteSpace(secret))
        {
            return false;
        }

        var expected = ComputeSignature(rawBody, secret);
        var provided = signatureHeader.Trim();

        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);

        return expectedBytes.Length == providedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
