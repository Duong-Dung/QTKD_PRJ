namespace Qtkd.Modules.Notification.Options;

public sealed class ContractExpiryReminderOptions
{
    public const string SectionName = "Notification:ContractExpiryReminder";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Có chạy quét ngay khi khởi động API hay chỉ chạy theo lịch cron.
    /// </summary>
    public bool RunOnStartup { get; set; } = false;

    /// <summary>
    /// Biểu thức cron 5 trường chuẩn: "phút giờ ngày tháng thứ" (mặc định 00:10 hằng ngày, sau job chuyển trạng thái 00:05).
    /// </summary>
    public string CronExpression { get; set; } = "10 0 * * *";

    /// <summary>
    /// Múi giờ nghiệp vụ (mặc định giờ Việt Nam +07:00).
    /// </summary>
    public int BusinessTimezoneOffsetHours { get; set; } = 7;

    /// <summary>
    /// Chu kỳ kiểm tra lịch cron (giây).
    /// </summary>
    public int PollIntervalSeconds { get; set; } = 60;

    /// <summary>
    /// Các mốc ngày nhắc trước khi hợp đồng hết hạn (VD: 30, 15, 7, 1 ngày).
    /// </summary>
    public int[] ThresholdDays { get; set; } = [30, 15, 7, 1];
}
