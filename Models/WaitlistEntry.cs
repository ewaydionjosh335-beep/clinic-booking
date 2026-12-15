using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public enum WaitlistStatus
{
    Active = 0,
    Notified = 1,
    Left = 2,
    Expired = 3
}

public static class WaitlistStatusExtensions
{
    public static string ToDisplayName(this WaitlistStatus status) =>
        status switch
        {
            WaitlistStatus.Active => "Waiting",
            WaitlistStatus.Notified => "Slot Opened",
            WaitlistStatus.Left => "Left",
            WaitlistStatus.Expired => "Expired",
            _ => status.ToString()
        };

    public static string ToBadgeClass(this WaitlistStatus status) =>
        status switch
        {
            WaitlistStatus.Active => "cb-status-badge cb-status-pending",
            WaitlistStatus.Notified => "cb-status-badge cb-status-confirmed",
            WaitlistStatus.Left => "cb-status-badge cb-status-cancelled",
            WaitlistStatus.Expired => "cb-status-badge cb-status-cancelled",
            _ => "cb-status-badge cb-status-cancelled"
        };
}

public class WaitlistEntry
{
    public int Id { get; set; }

    [Required]
    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    [Required]
    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    [Required]
    public int ClinicServiceId { get; set; }
    public ClinicService? ClinicService { get; set; }

    [Required]
    public DateOnly PreferredDate { get; set; }

    [Required, StringLength(500)]
    public string Reason { get; set; } = string.Empty;

    public WaitlistStatus Status { get; set; } = WaitlistStatus.Active;

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastNotifiedAtUtc { get; set; }
    public int NotificationCount { get; set; }
}
