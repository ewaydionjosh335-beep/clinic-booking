using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public class AppointmentFeedback
{
    public int Id { get; set; }

    public int AppointmentId { get; set; }
    public Appointment? Appointment { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    [Range(1, 5)]
    public int Rating { get; set; }

    [StringLength(500)]
    public string? Comment { get; set; }

    [Required, StringLength(450)]
    public string SubmittedByUserId { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    public bool IsHidden { get; set; }

    [StringLength(500)]
    public string? ModerationReason { get; set; }

    [StringLength(256)]
    public string? ModeratedBy { get; set; }

    public DateTime? ModeratedAtUtc { get; set; }

    public ICollection<FeedbackModerationLog> ModerationHistory { get; set; } = [];
}
