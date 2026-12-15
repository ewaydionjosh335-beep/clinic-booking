using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public class GroupSession
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Please select a doctor.")]
    [Range(1, int.MaxValue, ErrorMessage = "Please select a doctor.")]
    [Display(Name = "Doctor")]
    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    [Required(ErrorMessage = "Please select a group service.")]
    [Range(1, int.MaxValue, ErrorMessage = "Please select a group service.")]
    [Display(Name = "Group Service")]
    public int ClinicServiceId { get; set; }
    public ClinicService? ClinicService { get; set; }

    [Required]
    [Display(Name = "Start Time")]
    public DateTime StartTime { get; set; }

    [Required]
    [Display(Name = "End Time")]
    public DateTime EndTime { get; set; }

    [Range(2, 100, ErrorMessage = "Capacity must be between 2 and 100 seats.")]
    public int Capacity { get; set; } = 10;

    public bool IsCancelled { get; set; }

    [StringLength(500)]
    public string? CancellationReason { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CancelledAtUtc { get; set; }

    public ICollection<Appointment> Appointments { get; set; } = [];
}
