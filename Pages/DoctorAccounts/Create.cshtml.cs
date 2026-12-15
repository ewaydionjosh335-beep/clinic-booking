using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.DoctorAccounts;

[Authorize(Roles = Roles.Admin)]
public class CreateModel(DoctorAccountService doctorAccountService) : PageModel
{
    [BindProperty]
    public CreateDoctorAccountInput Input { get; set; } = new();

    public List<Doctor> UnlinkedDoctors { get; private set; } = [];

    public class CreateDoctorAccountInput
    {
        [Required(ErrorMessage = "Please select a doctor.")]
        [Range(1, int.MaxValue, ErrorMessage = "Please select a doctor.")]
        [Display(Name = "Doctor")]
        public int DoctorId { get; set; }

        [Required, StringLength(100), EmailAddress]
        [Display(Name = "Login Email")]
        public string Email { get; set; } = string.Empty;

        [Required, DataType(DataType.Password)]
        [StringLength(100, MinimumLength = 6)]
        public string Password { get; set; } = string.Empty;

        [Required, DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
        [Display(Name = "Confirm Password")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public async Task OnGetAsync(int? doctorId = null)
    {
        UnlinkedDoctors = await doctorAccountService.GetUnlinkedDoctorsAsync();
        if (doctorId.HasValue)
        {
            var matched = UnlinkedDoctors.FirstOrDefault(d => d.Id == doctorId.Value);
            if (matched is not null)
            {
                Input.DoctorId = matched.Id;
                Input.Email = matched.Email;
            }
        }
    }

    public async Task<IActionResult> OnPostAsync()
    {
        UnlinkedDoctors = await doctorAccountService.GetUnlinkedDoctorsAsync();
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await doctorAccountService.CreateAsync(Input.DoctorId, Input.Email, Input.Password);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not create doctor account.");
            return Page();
        }

        TempData["StatusMessage"] = $"Doctor account {Input.Email.Trim()} created.";
        return RedirectToPage("./Index");
    }
}
