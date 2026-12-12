using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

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
            var ownPatient = userId is null ? null : await patientService.GetByUserIdAsync(userId);
            if (ownPatient is null || ownPatient.Id != id)
            {
                return Forbid();
            }

            Patient = ownPatient;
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
            var ownPatient = userId is null ? null : await patientService.GetByUserIdAsync(userId);
            if (ownPatient is null || ownPatient.Id != id)
            {
                return Forbid();
            }

            // Never trust a Patient.Id posted from a patient form.
            Patient.Id = ownPatient.Id;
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
