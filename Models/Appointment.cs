using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public enum AppointmentStatus
{
    // Keep integer values 0, 1, 2 intact so existing DB rows map Scheduled(0) -> Confirmed(0).
    Confirmed = 0,
    Completed = 1,
    Cancelled = 2,
    Pending = 3,
    [Display(Name = "No-Show")]
    NoShow = 4
}

public static class AppointmentStatusExtensions
{
    public static bool IsActive(this AppointmentStatus status) =>
        status is AppointmentStatus.Pending or AppointmentStatus.Confirmed;

    public static string ToDisplayName(this AppointmentStatus status) =>
        status == AppointmentStatus.NoShow ? "No-Show" : status.ToString();

    public static string ToBadgeClass(this AppointmentStatus status) =>
        status switch
        {
            AppointmentStatus.Pending => "cb-status-badge cb-status-pending",
            AppointmentStatus.Confirmed => "cb-status-badge cb-status-confirmed",
            AppointmentStatus.Completed => "cb-status-badge cb-status-completed",
            AppointmentStatus.Cancelled => "cb-status-badge cb-status-cancelled",
            AppointmentStatus.NoShow => "cb-status-badge cb-status-noshow",
            _ => "cb-status-badge cb-status-cancelled"
        };
}

public class Appointment
{
    public int Id { get; set; }

    [StringLength(20)]
    [Display(Name = "Reference")]
    public string BookingReference { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please select a patient.")]
    [Range(1, int.MaxValue, ErrorMessage = "Please select a patient.")]
    [Display(Name = "Patient")]
    public int PatientId { get; set; }

    public Patient? Patient { get; set; }

    [Required(ErrorMessage = "Please select a doctor.")]
    [Range(1, int.MaxValue, ErrorMessage = "Please select a doctor.")]
    [Display(Name = "Doctor")]
    public int DoctorId { get; set; }

    public Doctor? Doctor { get; set; }

    [Display(Name = "Service")]
    public int? ClinicServiceId { get; set; }

    public ClinicService? ClinicService { get; set; }

    [Required]
    [Display(Name = "Start Time")]
    public DateTime StartTime { get; set; }

    [Required]
    [Display(Name = "End Time")]
    public DateTime EndTime { get; set; }

    [Required, StringLength(500)]
    public string Reason { get; set; } = string.Empty;

    public AppointmentStatus Status { get; set; } = AppointmentStatus.Confirmed;
    public DateTime CreatedAt { get; set; }
    public DateTime? ReminderSentAtUtc { get; set; }

    public ICollection<AppointmentStatusHistory> StatusHistory { get; set; } = [];
}
