using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Packages;

[Authorize(Roles = Roles.AdminOrStaff)]
public class IndexModel(
    PackageService packageService,
    PatientService patientService,
    ClinicClock clock) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public int? PatientId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    [BindProperty]
    public AssignPackageInput AssignInput { get; set; } = new();

    [BindProperty]
    [StringLength(PackageService.MaxCancellationReasonLength)]
    public string? CancellationReason { get; set; }

    public List<PatientPackage> AssignedPackages { get; private set; } = [];
    public List<PackageTemplate> ActiveTemplates { get; private set; } = [];
    public SelectList PatientOptions { get; private set; } = null!;
    public SelectList TemplateOptions { get; private set; } = null!;
    public DateOnly ClinicToday => clock.Today;
    public string ClinicTimeZoneId => clock.TimeZoneId;
    public bool IsAdmin => User.IsInRole(Roles.Admin);

    public bool HasActiveFilters =>
        (PatientId.HasValue && PatientId.Value > 0) ||
        (!string.IsNullOrWhiteSpace(Status) && !string.Equals(Status, "all", StringComparison.OrdinalIgnoreCase));

    public class AssignPackageInput
    {
        [Range(1, int.MaxValue, ErrorMessage = "Please select a patient.")]
        public int PatientId { get; set; }

        [Range(1, int.MaxValue, ErrorMessage = "Please select a package template.")]
        public int TemplateId { get; set; }

        public bool OfflinePaymentConfirmed { get; set; }
    }

    public DateTime ToClinicTime(DateTime utcTime) =>
        clock.ToClinicTime(new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)));

    public async Task OnGetAsync()
    {
        await LoadPageDataAsync();
    }

    public async Task<IActionResult> OnPostAssignAsync()
    {
        var result = await packageService.AssignToPatientAsync(
            AssignInput.PatientId,
            AssignInput.TemplateId,
            User.GetActorLabel(),
            AssignInput.OfflinePaymentConfirmed);

        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? $"Assigned \"{result.Package!.PackageName}\" (expires {result.Package.ExpiresOn:yyyy-MM-dd})."
            : result.Error;

        return RedirectToPage("./Index", new { PatientId, Status });
    }

    public async Task<IActionResult> OnPostCancelAsync(int id)
    {
        if (!User.IsInRole(Roles.Admin))
        {
            return Forbid();
        }

        var result = await packageService.CancelPatientPackageAsync(
            id,
            CancellationReason,
            User.GetActorLabel());

        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? "Patient package cancelled."
            : result.Error;

        return RedirectToPage("./Index", new { PatientId, Status });
    }

    private async Task LoadPageDataAsync()
    {
        AssignedPackages = await packageService.GetAllAssignedAsync(PatientId, Status);
        ActiveTemplates = await packageService.GetActiveTemplatesAsync();

        var patients = await patientService.GetAllAsync();
        PatientOptions = new SelectList(
            patients.Select(p => new
            {
                p.Id,
                Label = p.IsDependent
                    ? $"{p.FirstName} {p.LastName} ({p.Relationship ?? "Dependent"} — {p.GuardianUser?.Email ?? p.Email})"
                    : $"{p.FirstName} {p.LastName} ({p.Email})"
            }),
            "Id",
            "Label",
            AssignInput.PatientId);

        TemplateOptions = new SelectList(
            ActiveTemplates.Select(t => new
            {
                t.Id,
                Label = $"{t.Name} ({t.TotalSessions} sessions · {t.ValidityDays} days)"
            }),
            "Id",
            "Label",
            AssignInput.TemplateId);
    }
}
