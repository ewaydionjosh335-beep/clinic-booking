using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public class FeedbackModerationLog
{
    public int Id { get; set; }

    public int FeedbackId { get; set; }
    public AppointmentFeedback? Feedback { get; set; }

    [Required, StringLength(20)]
    public string Action { get; set; } = string.Empty;

    [Required, StringLength(500)]
    public string Reason { get; set; } = string.Empty;

    [Required, StringLength(256)]
    public string ChangedBy { get; set; } = string.Empty;

    public DateTime ChangedAtUtc { get; set; }
}
