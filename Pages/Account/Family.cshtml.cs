using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using ClinicBooking.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Account;

[Authorize(Roles = Roles.Patient)]
public class FamilyModel(PatientService patientService, ClinicClock clock) : PageModel
{
    public Patient? PrimaryPatient { get; private set; }
    public List<Patient> Dependents { get; private set; } = [];
    public Dictionary<int, bool> DependentHasAppointments { get; private set; } = [];
    public IReadOnlyList<string> Relationships => PatientService.AllowedRelationships;
    public DateOnly ClinicToday => clock.Today;

    [BindProperty]
    public AddDependentInput Input { get; set; } = new();

    public class AddDependentInput
    {
        [Required, StringLength(50)]
        [Display(Name = "First Name")]
        public string FirstName { get; set; } = string.Empty;

        [Required, StringLength(50)]
        [Display(Name = "Last Name")]
        public string LastName { get; set; } = string.Empty;

        [Required, StringLength(40)]
        [Display(Name = "Relationship")]
        public string Relationship { get; set; } = "Child";

        [Required, NotInFutureDate]
        [Display(Name = "Date of Birth")]
        public DateOnly? DateOfBirth { get; set; }

        [StringLength(20)]
        [RegularExpression(@"^(?:|(?=(?:.*\d){7,})[+\d\s\-().]{7,20})$",
            ErrorMessage = "Enter a valid phone number (7 to 20 characters, at least 7 digits) or leave blank to use your phone.")]
        [Display(Name = "Phone (optional)")]
        public string? Phone { get; set; }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        await LoadFamilyAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync()
    {
        var userId = User.GetUserId();
        if (userId is null)
        {
            return Forbid();
        }

        await LoadFamilyAsync();
        if (PrimaryPatient is null)
        {
            return Forbid();
        }

        if (!ModelState.IsValid || !Input.DateOfBirth.HasValue)
        {
            return Page();
        }

        var result = await patientService.AddDependentAsync(
            userId,
            Input.FirstName,
            Input.LastName,
            Input.DateOfBirth.Value,
            Input.Relationship,
            Input.Phone);

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not add family member.");
            return Page();
        }

        TempData["StatusMessage"] = $"Added {result.Dependent!.FirstName} {result.Dependent.LastName} ({result.Dependent.Relationship}) to your family members.";
        return RedirectToPage("./Family");
    }

    public async Task<IActionResult> OnPostRemoveAsync(int id)
    {
        var userId = User.GetUserId();
        if (userId is null)
        {
            return Forbid();
        }

        var target = await patientService.GetByIdAsync(id);
        if (target is null)
        {
            return NotFound();
        }

        if (!string.Equals(target.GuardianUserId, userId, StringComparison.Ordinal))
        {
            return Forbid();
        }

        var (removed, error) = await patientService.RemoveDependentAsync(userId, id);
        TempData[removed ? "StatusMessage" : "ErrorMessage"] = removed
            ? $"Removed {target.FirstName} {target.LastName} from your family members."
            : error;

        return RedirectToPage("./Family");
    }

    private async Task LoadFamilyAsync()
    {
        var userId = User.GetUserId();
        if (userId is null)
        {
            return;
        }

        PrimaryPatient = await patientService.GetByUserIdAsync(userId);
        Dependents = await patientService.GetDependentsAsync(userId);
        DependentHasAppointments = [];
        foreach (var dep in Dependents)
        {
            DependentHasAppointments[dep.Id] = await patientService.HasAppointmentsAsync(dep.Id);
        }
    }
}
