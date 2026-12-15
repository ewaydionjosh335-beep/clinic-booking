using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize(Roles = Roles.Doctor)]
public class MyProfileModel(DoctorService doctorService) : PageModel
{
    public Doctor? OwnDoctor { get; private set; }
    public string Initials { get; private set; } = "DR";

    [BindProperty]
    public SelfProfileInput Input { get; set; } = new();

    public class SelfProfileInput
    {
        [StringLength(DoctorService.MaxBioLength)]
        [Display(Name = "Short Bio")]
        public string? Bio { get; set; }

        [StringLength(DoctorService.MaxLanguagesLength)]
        [Display(Name = "Languages Spoken")]
        public string? LanguagesSpoken { get; set; }

        [Display(Name = "Accepting New Patients")]
        public bool AcceptingNewPatients { get; set; } = true;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var userId = User.GetUserId();
        OwnDoctor = userId is null ? null : await doctorService.GetByUserIdAsync(userId);
        if (OwnDoctor is null)
        {
            return Page();
        }

        Initials = DoctorService.GetInitials(OwnDoctor.FullName);
        Input = new SelfProfileInput
        {
            Bio = OwnDoctor.Bio,
            LanguagesSpoken = OwnDoctor.LanguagesSpoken,
            AcceptingNewPatients = OwnDoctor.AcceptingNewPatients
        };

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var userId = User.GetUserId();
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Forbid();
        }

        OwnDoctor = await doctorService.GetByUserIdAsync(userId);
        if (OwnDoctor is null)
        {
            return Forbid();
        }

        Initials = DoctorService.GetInitials(OwnDoctor.FullName);

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await doctorService.UpdateSelfProfileAsync(
            userId,
            new DoctorSelfProfileInput(
                Input.Bio,
                Input.LanguagesSpoken,
                Input.AcceptingNewPatients));

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not update your profile.");
            return Page();
        }

        TempData["StatusMessage"] = "Your doctor profile has been updated.";
        return RedirectToPage("./MyProfile");
    }
}
