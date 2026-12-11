using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Account;

[Authorize(Roles = Roles.Patient)]
public class ProfileModel(PatientService patientService) : PageModel
{
    public async Task<IActionResult> OnGetAsync()
    {
        var userId = User.GetUserId();
        var patient = userId is null ? null : await patientService.GetByUserIdAsync(userId);
        if (patient is null)
        {
            return Page();
        }

        return RedirectToPage("/Patients/Details", new { id = patient.Id });
    }
}
