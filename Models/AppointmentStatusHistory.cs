using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public class AppointmentStatusHistory
{
    public int Id { get; set; }

    public int AppointmentId { get; set; }
    public Appointment? Appointment { get; set; }

    public AppointmentStatus? FromStatus { get; set; }
    public AppointmentStatus ToStatus { get; set; }

    [Required, StringLength(50)]
    public string Action { get; set; } = string.Empty;

    [Required, StringLength(256)]
    public string ChangedBy { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Notes { get; set; }

    public DateTime ChangedAtUtc { get; set; }
}
