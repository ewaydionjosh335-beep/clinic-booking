using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize(Roles = Roles.Admin)]
public class CreateModel(DoctorService doctorService) : PageModel
{
    [BindProperty]
    public Doctor Doctor { get; set; } = new();

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var profileError = DoctorService.ValidateProfileFields(
            DoctorService.NormalizeBio(Doctor.Bio),
            DoctorService.NormalizeLanguages(Doctor.LanguagesSpoken),
            Doctor.ConsultationFeePhp);
        if (profileError is not null)
        {
            ModelState.AddModelError(string.Empty, profileError);
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        await doctorService.CreateAsync(Doctor);
        TempData["StatusMessage"] = $"Doctor {Doctor.FullName} created.";
        return RedirectToPage("./Index");
    }
}
