using System.ComponentModel.DataAnnotations;
using ClinicBooking.Validation;
using Microsoft.AspNetCore.Identity;

namespace ClinicBooking.Models;

public class Patient
{
    public int Id { get; set; }

    [Required, StringLength(50)]
    [Display(Name = "First Name")]
    public string FirstName { get; set; } = string.Empty;

    [Required, StringLength(50)]
    [Display(Name = "Last Name")]
    public string LastName { get; set; } = string.Empty;

    [Required, StringLength(100), EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(20)]
    [RegularExpression(@"^(?=(?:.*\d){7,})[+\d\s\-().]{7,20}$",
        ErrorMessage = "Enter a valid phone number (7 to 20 characters, at least 7 digits).")]
    public string Phone { get; set; } = string.Empty;

    [Required, NotInFutureDate]
    [Display(Name = "Date of Birth")]
    public DateOnly DateOfBirth { get; set; }

    public DateTime CreatedAt { get; set; }

    public string? UserId { get; set; }
    public IdentityUser? User { get; set; }

    public string? GuardianUserId { get; set; }
    public IdentityUser? GuardianUser { get; set; }

    [StringLength(40)]
    public string? Relationship { get; set; }

    public bool IsDependent => !string.IsNullOrEmpty(GuardianUserId);

    public ICollection<Appointment> Appointments { get; set; } = [];
    public ICollection<WaitlistEntry> WaitlistEntries { get; set; } = [];
}
