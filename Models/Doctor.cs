using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace ClinicBooking.Models;

public class Doctor
{
    public int Id { get; set; }

    [Required, StringLength(100)]
    [Display(Name = "Full Name")]
    public string FullName { get; set; } = string.Empty;

    [Required, StringLength(100)]
    public string Specialization { get; set; } = string.Empty;

    [Required, StringLength(100), EmailAddress]
    public string Email { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    [StringLength(600)]
    [Display(Name = "Short Bio")]
    public string? Bio { get; set; }

    [StringLength(200)]
    [Display(Name = "Languages Spoken")]
    public string? LanguagesSpoken { get; set; }

    [Range(0, 1_000_000, ErrorMessage = "Consultation fee must be between 0 and 1,000,000 PHP.")]
    [Display(Name = "Consultation Fee (PHP)")]
    public decimal? ConsultationFeePhp { get; set; }

    [Display(Name = "Accepting New Patients")]
    public bool AcceptingNewPatients { get; set; } = true;

    [StringLength(260)]
    public string? PhotoPath { get; set; }

    public string? UserId { get; set; }
    public IdentityUser? User { get; set; }

    public ICollection<Appointment> Appointments { get; set; } = [];
    public ICollection<DoctorSchedule> Schedules { get; set; } = [];
    public ICollection<DoctorLeave> Leaves { get; set; } = [];
    public ICollection<AppointmentFeedback> Feedbacks { get; set; } = [];
    public ICollection<ClinicServiceDoctor> ServiceDoctors { get; set; } = [];
    public ICollection<GroupSession> GroupSessions { get; set; } = [];
}
