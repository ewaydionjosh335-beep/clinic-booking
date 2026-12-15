using Microsoft.Extensions.Options;

namespace ClinicBooking.Services;

public sealed class ClinicOptions
{
    public const string SectionName = "Clinic";

    public string TimeZoneId { get; set; } = ClinicClock.DefaultTimeZoneId;
    public int MinimumNoticeMinutes { get; set; } = 120;
    public int BookingWindowDays { get; set; } = 60;
    public int SlotIntervalMinutes { get; set; } = 15;
    public int PatientModifyCutoffHours { get; set; } = 24;
    public int NoShowGracePeriodMinutes { get; set; } = 15;
    public int ReminderLeadHours { get; set; } = 24;
    public int ReminderPollIntervalMinutes { get; set; } = 5;
    public bool ConsumePackageSessionOnNoShow { get; set; } = false;
}

public class ClinicClock
{
    public const string DefaultTimeZoneId = "Asia/Manila";

    private readonly TimeProvider _timeProvider;

    public string TimeZoneId { get; }
    public string IanaTimeZoneId { get; }
    public TimeZoneInfo TimeZone { get; }

    public ClinicClock(TimeProvider timeProvider, IOptions<ClinicOptions> options)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        var configured = options?.Value?.TimeZoneId;
        TimeZoneId = string.IsNullOrWhiteSpace(configured) ? DefaultTimeZoneId : configured.Trim();
        TimeZone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        IanaTimeZoneId = TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneId, out var ianaId)
            ? ianaId
            : TimeZoneId;
    }

    public static ClinicClock Create(TimeProvider? timeProvider = null, string? timeZoneId = null) =>
        new(
            timeProvider ?? TimeProvider.System,
            Options.Create(new ClinicOptions
            {
                TimeZoneId = string.IsNullOrWhiteSpace(timeZoneId) ? DefaultTimeZoneId : timeZoneId.Trim()
            }));

    /// <summary>Current UTC instant as a DateTimeOffset.</summary>
    public DateTimeOffset UtcNowOffset => _timeProvider.GetUtcNow();

    /// <summary>Current UTC timestamp (DateTimeKind.Utc) for audit columns.</summary>
    public DateTime UtcNow => UtcNowOffset.UtcDateTime;

    /// <summary>Current clinic local time with its UTC offset.</summary>
    public DateTimeOffset NowOffset => TimeZoneInfo.ConvertTime(UtcNowOffset, TimeZone);

    /// <summary>Current clinic local wall-clock time (DateTimeKind.Unspecified) for appointment rules.</summary>
    public DateTime Now => NowOffset.DateTime;

    /// <summary>Current calendar date in the clinic's time zone.</summary>
    public DateOnly Today => DateOnly.FromDateTime(Now);

    /// <summary>Current UTC offset of the clinic's time zone.</summary>
    public TimeSpan CurrentUtcOffset => NowOffset.Offset;

    /// <summary>Converts an instant to clinic local wall-clock time.</summary>
    public DateTime ToClinicTime(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, TimeZone).DateTime;
}
