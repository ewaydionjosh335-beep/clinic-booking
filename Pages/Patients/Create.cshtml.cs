using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

[Authorize(Roles = Roles.AdminOrStaff)]
public class CreateModel(PatientService patientService, ClinicClock clock) : PageModel
{
    public DateOnly ClinicToday => clock.Today;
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
