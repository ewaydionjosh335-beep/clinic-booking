using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

public class CreateModel(PatientService patientService) : PageModel
{
    [BindProperty]
    public Patient Patient { get; set; } = new();

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        await patientService.CreateAsync(Patient);
        TempData["StatusMessage"] = $"Patient {Patient.FirstName} {Patient.LastName} created.";
        return RedirectToPage("./Index");
    }
}
