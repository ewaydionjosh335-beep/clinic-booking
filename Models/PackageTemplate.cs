using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public class PackageTemplate
{
    public int Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = string.Empty;

    [Range(1, 200, ErrorMessage = "Number of sessions must be between 1 and 200.")]
    [Display(Name = "Number of Sessions")]
    public int TotalSessions { get; set; } = 5;

    [Range(1, 1095, ErrorMessage = "Validity must be between 1 and 1,095 days.")]
    [Display(Name = "Validity (days)")]
    public int ValidityDays { get; set; } = 90;

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    public ICollection<PackageTemplateService> CoveredServices { get; set; } = [];
    public ICollection<PatientPackage> AssignedPackages { get; set; } = [];
}
