using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

[Authorize(Roles = Roles.AdminStaffOrPatient)]
public class EditModel(PatientService patientService, ClinicClock clock) : PageModel
{
    public DateOnly ClinicToday => clock.Today;
    [BindProperty]
    public Patient Patient { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            var userId = User.GetUserId();
            if (userId is null || !await patientService.CanAccountAccessPatientAsync(userId, id))
            {
                return Forbid();
            }

            var ownedPatient = await patientService.GetByIdAsync(id);
            if (ownedPatient is null)
            {
                return NotFound();
            }

            Patient = ownedPatient;
            return Page();
        }

        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        Patient = patient;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            var userId = User.GetUserId();
            if (userId is null || !await patientService.CanAccountAccessPatientAsync(userId, id))
            {
                return Forbid();
            }

            // Never trust a Patient.Id posted from a patient form; bind strictly to the authorized route id.
            Patient.Id = id;
        }
        else
        {
            Patient.Id = id;
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var updated = await patientService.UpdateAsync(Patient);
        if (!updated)
        {
            return NotFound();
        }

        TempData["StatusMessage"] = $"Patient {Patient.FirstName} {Patient.LastName} updated.";
        return User.IsStaffOrAdmin()
            ? RedirectToPage("./Index")
            : RedirectToPage("./Details", new { id = Patient.Id });
    }
}
