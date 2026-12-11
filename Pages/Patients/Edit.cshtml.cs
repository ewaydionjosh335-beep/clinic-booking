using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

public class EditModel(PatientService patientService) : PageModel
{
    [BindProperty]
    public Patient Patient { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        Patient = patient;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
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
        return RedirectToPage("./Index");
    }
}
