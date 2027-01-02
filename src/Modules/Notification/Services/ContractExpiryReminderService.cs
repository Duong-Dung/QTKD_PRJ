using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Notification.DTOs;
using Qtkd.Modules.Notification.Entities;
using Qtkd.Modules.Notification.Options;

namespace Qtkd.Modules.Notification.Services;

public interface IContractExpiryReminderService
{
    Task<int> ProcessExpiringContractsAsync(DateOnly effectiveDate, CancellationToken ct = default);
}

/// <summary>
/// Dịch vụ quét hợp đồng sắp hết hạn theo các mốc ngày cấu hình được và tạo thông báo chống trùng (TASK-102).
/// </summary>
public sealed class ContractExpiryReminderService(
    INotificationDocumentLookup documentLookup,
    INotificationService notificationService,
    IOptionsMonitor<ContractExpiryReminderOptions> options) : IContractExpiryReminderService
{
    public async Task<int> ProcessExpiringContractsAsync(DateOnly effectiveDate, CancellationToken ct = default)
    {
        var opts = options.CurrentValue;
        if (!opts.Enabled)
        {
            return 0;
        }

        var thresholds = (opts.ThresholdDays ?? [30, 15, 7, 1])
            .Where(d => d >= 0)
            .Distinct()
            .OrderBy(d => d)
            .ToArray();

        if (thresholds.Length == 0)
        {
            return 0;
        }

        var maxThreshold = thresholds[^1];
        var expiringContracts = await documentLookup.GetExpiringContractsAsync(effectiveDate, maxThreshold, ct);
        if (expiringContracts.Count == 0)
        {
            return 0;
        }

        var requests = new List<CreateNotificationRequest>();

        foreach (var contract in expiringContracts)
        {
            var daysRemaining = contract.EffectiveTo.DayNumber - effectiveDate.DayNumber;
            if (daysRemaining < 0)
            {
                continue;
            }

            // Chọn mốc nhắc gần nhất >= số ngày còn lại (VD: ngưỡng [1, 7, 15, 30], còn 6 ngày -> mốc 7 ngày).
            // Đảm bảo không bỏ sót nếu job bị gián đoạn 1 ngày, đồng thời mỗi (contract, effectiveTo, milestone, user) chỉ gửi đúng 1 lần.
            int? matchedMilestone = null;
            foreach (var threshold in thresholds)
            {
                if (daysRemaining <= threshold)
                {
                    matchedMilestone = threshold;
                    break;
                }
            }

            if (!matchedMilestone.HasValue)
            {
                continue;
            }

            var recipients = CollectRecipients(contract);
            if (recipients.Count == 0)
            {
                continue;
            }

            var title = daysRemaining == 0
                ? $"Hợp đồng {contract.Code} hết hạn hôm nay"
                : $"Hợp đồng {contract.Code} sắp hết hạn (còn {daysRemaining} ngày)";

            var customerSuffix = string.IsNullOrWhiteSpace(contract.CustomerName)
                ? string.Empty
                : $" - Khách hàng: {contract.CustomerName.Trim()}";

            var content = daysRemaining == 0
                ? $"Hợp đồng {contract.Code} ({contract.Title}{customerSuffix}) sẽ hết hiệu lực trong hôm nay ({contract.EffectiveTo:dd/MM/yyyy}). Vui lòng rà soát gia hạn hoặc lập phụ lục."
                : $"Hợp đồng {contract.Code} ({contract.Title}{customerSuffix}) sẽ hết hiệu lực vào ngày {contract.EffectiveTo:dd/MM/yyyy} (còn {daysRemaining} ngày, mốc nhắc {matchedMilestone.Value} ngày).";

            var actionUrl = NotificationFormattingHelper.BuildActionUrl("Contract", contract.ContractId);

            foreach (var userId in recipients)
            {
                var dedupKey = BuildDeduplicationKey(
                    contract.ContractId,
                    contract.EffectiveTo,
                    matchedMilestone.Value,
                    userId);

                requests.Add(new CreateNotificationRequest(
                    UserId: userId,
                    Title: title,
                    Content: content,
                    Type: NotificationTypes.ContractExpiring,
                    EntityType: "Contract",
                    EntityId: contract.ContractId,
                    ActionUrl: actionUrl,
                    DeduplicationKey: dedupKey));
            }
        }

        return await notificationService.CreateBatchAsync(requests, ct);
    }

    public static string BuildDeduplicationKey(Guid contractId, DateOnly effectiveTo, int milestoneDays, Guid userId)
        => $"contract-expiry:{contractId:N}:{effectiveTo:yyyyMMdd}:d{milestoneDays}:user:{userId:N}";

    private static IReadOnlyList<Guid> CollectRecipients(ExpiringContractSnapshot contract)
    {
        var recipients = new List<Guid>(3);
        var seen = new HashSet<Guid>();

        void Add(Guid? userId)
        {
            if (userId.HasValue && userId.Value != Guid.Empty && seen.Add(userId.Value))
            {
                recipients.Add(userId.Value);
            }
        }

        Add(contract.OwnerUserId);
        Add(contract.PaymentOwnerUserId);
        Add(contract.CreatedBy);
        return recipients;
    }
}

/// <summary>
/// BackgroundService độc lập chạy theo lịch cron (tái sử dụng <see cref="DailyCronSchedule"/>) để nhắc hợp đồng sắp hết hạn (TASK-102).
/// </summary>
public sealed class ContractExpiryReminderHostedService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IOptionsMonitor<ContractExpiryReminderOptions> options,
    ILogger<ContractExpiryReminderHostedService> logger) : BackgroundService
{
    private DateTimeOffset? _lastCronMinute;

    public async Task<int> RunOnceAsync(DateOnly? effectiveDateOverride = null, CancellationToken ct = default)
    {
        var opts = options.CurrentValue;
        var businessNow = GetBusinessNow(opts.BusinessTimezoneOffsetHours);
        var effectiveDate = effectiveDateOverride ?? DateOnly.FromDateTime(businessNow.DateTime);

        await using var scope = scopeFactory.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IContractExpiryReminderService>();
        var createdCount = await service.ProcessExpiringContractsAsync(effectiveDate, ct);

        logger.LogInformation(
            "ContractExpiryReminderHostedService ngày {EffectiveDate} đã tạo {Count} thông báo nhắc hết hạn hợp đồng.",
            effectiveDate,
            createdCount);

        return createdCount;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = options.CurrentValue;
        if (!opts.Enabled)
        {
            logger.LogInformation("ContractExpiryReminderHostedService đang tắt theo cấu hình.");
            return;
        }

        if (opts.RunOnStartup)
        {
            try
            {
                await RunOnceAsync(null, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi khi chạy lần đầu ContractExpiryReminderHostedService.");
            }
        }

        var pollDelay = TimeSpan.FromSeconds(Math.Max(5, opts.PollIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(pollDelay, timeProvider, stoppingToken);
                var currentOpts = options.CurrentValue;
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

                if (_lastCronMinute != minuteBucket && schedule.Matches(businessNow))
                {
                    _lastCronMinute = minuteBucket;
                    await RunOnceAsync(DateOnly.FromDateTime(businessNow.DateTime), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi trong vòng lặp ContractExpiryReminderHostedService.");
            }
        }
    }

    private DateTimeOffset GetBusinessNow(int offsetHours)
    {
        var utcNow = timeProvider.GetUtcNow();
        var offset = TimeSpan.FromHours(Math.Clamp(offsetHours, -12, 14));
        return utcNow.ToOffset(offset);
    }
}
