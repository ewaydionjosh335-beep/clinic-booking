using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public class DoctorLeave
{
    public int Id { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    [Required]
    [Display(Name = "Start Date")]
    public DateOnly StartDate { get; set; }

    [Required]
    [Display(Name = "End Date")]
    public DateOnly EndDate { get; set; }

    [Required, StringLength(200)]
    public string Reason { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }
}
