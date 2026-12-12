using System.ComponentModel.DataAnnotations;
using ClinicBooking.Services;

namespace ClinicBooking.Models;

public class ClinicService
{
    public int Id { get; set; }

    [Required, StringLength(100)]
    public string Name { get; set; } = string.Empty;

    [Range(ClinicValidationService.MinDurationMinutes, ClinicValidationService.MaxDurationMinutes,
        ErrorMessage = "Duration must be between 15 and 120 minutes.")]
    [Display(Name = "Duration (minutes)")]
    public int DurationMinutes { get; set; } = 30;

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    public ICollection<Appointment> Appointments { get; set; } = [];
}
