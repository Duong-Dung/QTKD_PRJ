using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Qtkd.BuildingBlocks.Scheduling;

/// <summary>
/// Hợp đồng cho tác vụ chuyển trạng thái theo ngày (TASK-76).
/// Thiết kế tái sử dụng cho bảng giá (Approved -> Effective -> Expired) và hợp đồng ở Sprint sau (CTR-05: Approved -> Active).
/// </summary>
public interface IDailyStatusTransitionHandler
{
    string JobName { get; }
    Task<int> ExecuteAsync(DateOnly effectiveDate, CancellationToken ct = default);
}

public sealed class DailyStatusTransitionOptions
{
    public const string SectionName = "DailyStatusTransition";

    public bool Enabled { get; set; } = true;
    public bool RunOnStartup { get; set; } = true;

    /// <summary>
    /// Biểu thức cron 5 trường chuẩn: "phút giờ ngày tháng thứ" (mặc định 00:05 hằng ngày).
    /// </summary>
    public string CronExpression { get; set; } = "5 0 * * *";

    /// <summary>
    /// Múi giờ nghiệp vụ (mặc định giờ Việt Nam +07:00).
    /// </summary>
    public int BusinessTimezoneOffsetHours { get; set; } = 7;

    /// <summary>
    /// Chu kỳ kiểm tra cron (giây).
    /// </summary>
    public int PollIntervalSeconds { get; set; } = 60;
}

/// <summary>
/// Bộ phân tích và đối khớp biểu thức cron 5 trường (phút, giờ, ngày trong tháng, tháng, thứ trong tuần).
/// </summary>
public sealed class DailyCronSchedule
{
    private readonly HashSet<int> _minutes;
    private readonly HashSet<int> _hours;
    private readonly HashSet<int> _daysOfMonth;
    private readonly HashSet<int> _months;
    private readonly HashSet<int> _daysOfWeek;

    public string Expression { get; }

    private DailyCronSchedule(
        string expression,
        HashSet<int> minutes,
        HashSet<int> hours,
        HashSet<int> daysOfMonth,
        HashSet<int> months,
        HashSet<int> daysOfWeek)
    {
        Expression = expression;
        _minutes = minutes;
        _hours = hours;
        _daysOfMonth = daysOfMonth;
        _months = months;
        _daysOfWeek = daysOfWeek;
    }

    public static DailyCronSchedule Parse(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new ArgumentException("Biểu thức cron không được để trống.", nameof(expression));
        }

        var parts = expression.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5)
        {
            throw new FormatException($"Biểu thức cron '{expression}' phải gồm đúng 5 trường (phút giờ ngày tháng thứ).");
        }

        return new DailyCronSchedule(
            expression.Trim(),
            ParseField(parts[0], 0, 59),
            ParseField(parts[1], 0, 23),
            ParseField(parts[2], 1, 31),
            ParseField(parts[3], 1, 12),
            ParseField(parts[4], 0, 6));
    }

    public bool Matches(DateTimeOffset businessTime)
    {
        return _minutes.Contains(businessTime.Minute)
            && _hours.Contains(businessTime.Hour)
            && _daysOfMonth.Contains(businessTime.Day)
            && _months.Contains(businessTime.Month)
            && _daysOfWeek.Contains((int)businessTime.DayOfWeek);
    }

    private static HashSet<int> ParseField(string field, int min, int max)
    {
        var values = new HashSet<int>();
        foreach (var segment in field.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var stepParts = segment.Split('/');
            if (stepParts.Length > 2)
            {
                throw new FormatException($"Cú pháp cron không hợp lệ: '{segment}'.");
            }

            var step = 1;
            if (stepParts.Length == 2)
            {
                if (!int.TryParse(stepParts[1], out step) || step <= 0)
                {
                    throw new FormatException($"Bước nhảy cron không hợp lệ: '{segment}'.");
                }
            }

            var rangePart = stepParts[0];
            int start;
            int end;

            if (rangePart == "*")
            {
                start = min;
                end = max;
            }
            else if (rangePart.Contains('-'))
            {
                var bounds = rangePart.Split('-');
                if (bounds.Length != 2
                    || !int.TryParse(bounds[0], out start)
                    || !int.TryParse(bounds[1], out end)
                    || start < min
                    || end > max
                    || start > end)
                {
                    throw new FormatException($"Khoảng giá trị cron không hợp lệ: '{segment}'.");
                }
            }
            else
            {
                if (!int.TryParse(rangePart, out start) || start < min || start > max)
                {
                    throw new FormatException($"Giá trị cron không hợp lệ: '{segment}'.");
                }
                end = stepParts.Length == 2 ? max : start;
            }

            for (var v = start; v <= end; v += step)
            {
                values.Add(v);
            }
        }

        if (values.Count == 0)
        {
            throw new FormatException($"Trường cron '{field}' không có giá trị hợp lệ.");
        }

        return values;
    }
}

/// <summary>
/// Job nền hằng ngày chạy theo biểu thức cron và TimeProvider (TASK-76).
/// </summary>
public sealed class DailyStatusTransitionHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly IOptionsMonitor<DailyStatusTransitionOptions> _options;
    private readonly ILogger<DailyStatusTransitionHostedService> _logger;
    private DateTimeOffset? _lastCronMinuteUtc;

    public DailyStatusTransitionHostedService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptionsMonitor<DailyStatusTransitionOptions> options,
        ILogger<DailyStatusTransitionHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        var businessNow = GetBusinessNow(opts.BusinessTimezoneOffsetHours);
        var effectiveDate = DateOnly.FromDateTime(businessNow.DateTime);

        using var scope = _scopeFactory.CreateScope();
        var handlers = scope.ServiceProvider.GetServices<IDailyStatusTransitionHandler>().ToList();
        var totalUpdated = 0;

        foreach (var handler in handlers)
        {
            try
            {
                var updated = await handler.ExecuteAsync(effectiveDate, ct);
                totalUpdated += updated;
                _logger.LogInformation(
                    "Job [{JobName}] cho ngày {EffectiveDate} đã cập nhật {Count} bản ghi.",
                    handler.JobName,
                    effectiveDate,
                    updated);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Lỗi khi chạy job chuyển trạng thái [{JobName}] ngày {EffectiveDate}.", handler.JobName, effectiveDate);
            }
        }

        return totalUpdated;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = _options.CurrentValue;
        if (!opts.Enabled)
        {
            _logger.LogInformation("DailyStatusTransitionHostedService đang tắt qua cấu hình.");
            return;
        }

        if (opts.RunOnStartup)
        {
            await RunOnceAsync(stoppingToken);
        }

        var pollDelay = TimeSpan.FromSeconds(Math.Max(5, opts.PollIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(pollDelay, _timeProvider, stoppingToken);
                var currentOpts = _options.CurrentValue;
                if (!currentOpts.Enabled)
                {
                    continue;
                }

                var schedule = DailyCronSchedule.Parse(currentOpts.CronExpression);
                var businessNow = GetBusinessNow(currentOpts.BusinessTimezoneOffsetHours);
                var minuteBucket = new DateTimeOffset(
                    businessNow.Year,
                    businessNow.Month,
                    businessNow.Day,
                    businessNow.Hour,
                    businessNow.Minute,
                    0,
                    businessNow.Offset);

                if (_lastCronMinuteUtc != minuteBucket && schedule.Matches(businessNow))
                {
                    _lastCronMinuteUtc = minuteBucket;
                    await RunOnceAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi trong vòng lặp DailyStatusTransitionHostedService.");
            }
        }
    }

    private DateTimeOffset GetBusinessNow(int offsetHours)
    {
        var utcNow = _timeProvider.GetUtcNow();
        var offset = TimeSpan.FromHours(Math.Clamp(offsetHours, -12, 14));
        return utcNow.ToOffset(offset);
    }
}
