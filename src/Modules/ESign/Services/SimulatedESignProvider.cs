namespace Qtkd.Modules.ESign.Services;

public sealed record ProviderDispatchRequest(
    Guid SessionId,
    string DocumentCode,
    string DocumentHash,
    string SignerName,
    string SignerEmail,
    string CallbackUrl);

public sealed record ProviderDispatchResult(
    string ProviderSessionId,
    string ProviderName,
    DateTimeOffset DispatchedAt);

/// <summary>
/// Cổng dịch vụ ký điện tử mô phỏng (TASK-96, TASK-99).
/// Hỗ trợ bật/tắt trạng thái lỗi tạm thời (Outage) để demo & kiểm thử Outbox retry (APR-07).
/// </summary>
public interface ISimulatedESignProvider
{
    bool IsTemporarilyUnavailable { get; set; }
    Task<ProviderDispatchResult> SendAsync(ProviderDispatchRequest request, CancellationToken ct = default);
}

public sealed class SimulatedESignProvider(TimeProvider clock) : ISimulatedESignProvider
{
    private volatile bool _isUnavailable;

    public bool IsTemporarilyUnavailable
    {
        get => _isUnavailable;
        set => _isUnavailable = value;
    }

    public Task<ProviderDispatchResult> SendAsync(ProviderDispatchRequest request, CancellationToken ct = default)
    {
        if (_isUnavailable)
        {
            throw new InvalidOperationException(
                "Dịch vụ ký điện tử mô phỏng đang tạm ngưng (simulated outage) — sự kiện sẽ được Outbox Worker thử lại tự động.");
        }

        var providerSessionId = $"ESIGN-{request.SessionId.ToString("N")[..12].ToUpperInvariant()}";
        return Task.FromResult(new ProviderDispatchResult(
            providerSessionId,
            "QTKD-ESign-Simulator",
            clock.GetUtcNow().ToUniversalTime()));
    }
}
