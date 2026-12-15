using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize(Roles = Roles.Admin)]
public class EditModel(DoctorService doctorService) : PageModel
{
    [BindProperty]
    public Doctor Doctor { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var doctor = await doctorService.GetByIdAsync(id);
        if (doctor is null)
        {
            return NotFound();
        }

        Doctor = doctor;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        // Always bind the doctor ID from the route rather than trusting posted form fields.
        Doctor.Id = id;

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await doctorService.UpdateAdminAsync(Doctor);
        if (!result.Success)
        {
            if (string.Equals(result.Error, "Doctor not found.", StringComparison.Ordinal))
            {
                return NotFound();
            }

            ModelState.AddModelError(string.Empty, result.Error ?? "Could not update doctor.");
            return Page();
        }

        TempData["StatusMessage"] = $"Doctor {Doctor.FullName} updated.";
        return RedirectToPage("./Index");
    }
}
