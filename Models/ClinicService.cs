using System.ComponentModel.DataAnnotations;
using ClinicBooking.Services;

namespace ClinicBooking.Models;

public enum ServiceAudience
{
    Anyone = 0,
    [Display(Name = "New patients only")]
    NewPatientsOnly = 1,
    [Display(Name = "Returning patients only")]
    ReturningPatientsOnly = 2
}

public enum ServiceApprovalMode
{
    [Display(Name = "Needs staff approval")]
    StaffApproval = 0,
    [Display(Name = "Confirms automatically")]
    AutoConfirm = 1
}

public enum ServiceMode
{
    [Display(Name = "In-person")]
    InPerson = 0,
    [Display(Name = "Online")]
    Online = 1
}

public static class ServiceRuleDisplayExtensions
{
    public static string ToDisplayName(this ServiceAudience audience) =>
        audience switch
        {
            ServiceAudience.NewPatientsOnly => "New patients only",
            ServiceAudience.ReturningPatientsOnly => "Returning patients only",
            _ => "Anyone"
        };

    public static string ToDisplayName(this ServiceApprovalMode mode) =>
        mode switch
        {
            ServiceApprovalMode.AutoConfirm => "Confirms automatically",
            _ => "Needs staff approval"
        };

    public static string ToDisplayName(this ServiceMode mode) =>
        mode switch
        {
            ServiceMode.Online => "Online",
            _ => "In-person"
        };
}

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

    [Display(Name = "Patient Audience")]
    public ServiceAudience Audience { get; set; } = ServiceAudience.Anyone;

    [Range(0, 43_200, ErrorMessage = "Minimum notice must be between 0 and 43,200 minutes (30 days).")]
    [Display(Name = "Minimum Notice Override (minutes)")]
    public int? MinimumNoticeMinutesOverride { get; set; }

    [Range(1, 365, ErrorMessage = "Maximum advance days must be between 1 and 365.")]
    [Display(Name = "Maximum Advance Days Override")]
    public int? MaxAdvanceDaysOverride { get; set; }

    [Display(Name = "Approval Mode")]
    public ServiceApprovalMode ApprovalMode { get; set; } = ServiceApprovalMode.StaffApproval;

    [Display(Name = "Allow Patient Self-Booking")]
    public bool AllowPatientSelfBooking { get; set; } = true;

    [Range(1, 100, ErrorMessage = "Active booking limit must be between 1 and 100.")]
    [Display(Name = "Max Active Bookings per Patient")]
    public int? MaxActiveBookingsPerPatient { get; set; }

    [Display(Name = "Group Service")]
    public bool IsGroupService { get; set; }

    [Display(Name = "Visit Mode")]
    public ServiceMode Mode { get; set; } = ServiceMode.InPerson;

    public ICollection<Appointment> Appointments { get; set; } = [];
    public ICollection<ClinicServiceDoctor> ServiceDoctors { get; set; } = [];
    public ICollection<GroupSession> GroupSessions { get; set; } = [];
}
