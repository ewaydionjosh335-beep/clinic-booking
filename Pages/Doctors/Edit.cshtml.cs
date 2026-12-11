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

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var updated = await doctorService.UpdateAsync(Doctor);
        if (!updated)
        {
            return NotFound();
        }

        TempData["StatusMessage"] = $"Doctor {Doctor.FullName} updated.";
        return RedirectToPage("./Index");
    }
}
