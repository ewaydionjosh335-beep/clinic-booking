using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public enum AppointmentStatus
{
    // Keep integer values 0..4 intact so existing DB rows stay valid.
    Confirmed = 0,
    Completed = 1,
    Cancelled = 2,
    Pending = 3,
    [Display(Name = "No-Show")]
    NoShow = 4,
    Arrived = 5,
    [Display(Name = "In Consultation")]
    InConsultation = 6
}

public static class AppointmentStatusExtensions
{
    public static bool IsActive(this AppointmentStatus status) =>
        status is AppointmentStatus.Pending or AppointmentStatus.Confirmed;

    public static bool IsInQueue(this AppointmentStatus status) =>
        status is AppointmentStatus.Arrived or AppointmentStatus.InConsultation;

    public static string ToDisplayName(this AppointmentStatus status) =>
        status switch
        {
            AppointmentStatus.NoShow => "No-Show",
            AppointmentStatus.InConsultation => "In Consultation",
            _ => status.ToString()
        };

    public static string ToBadgeClass(this AppointmentStatus status) =>
        status switch
        {
            AppointmentStatus.Pending => "cb-status-badge cb-status-pending",
            AppointmentStatus.Confirmed => "cb-status-badge cb-status-confirmed",
            AppointmentStatus.Arrived => "cb-status-badge cb-status-arrived",
            AppointmentStatus.InConsultation => "cb-status-badge cb-status-inconsultation",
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

    [Display(Name = "Group Session")]
    public int? GroupSessionId { get; set; }

    public GroupSession? GroupSession { get; set; }

    [Display(Name = "Patient Package")]
    public int? PatientPackageId { get; set; }

    public PatientPackage? PatientPackage { get; set; }

    public PackageSessionState PackageSessionState { get; set; } = PackageSessionState.None;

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
    public DateOnly? QueueDate { get; set; }
    public int? QueueNumber { get; set; }
    public DateTime? ArrivedAtUtc { get; set; }
    public DateTime? ConsultationStartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? NextInLineNotifiedAtUtc { get; set; }

    public bool IsOnline { get; set; }

    [StringLength(500)]
    [Display(Name = "Meeting Link")]
    public string? MeetingLink { get; set; }

    public DateTime? MissingLinkReminderSentAtUtc { get; set; }

    public AppointmentFeedback? Feedback { get; set; }
    public ICollection<AppointmentStatusHistory> StatusHistory { get; set; } = [];
}
