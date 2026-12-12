using System.ComponentModel.DataAnnotations;
using ClinicBooking.Services;
using ClinicBooking.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Account;

[AllowAnonymous]
public class RegisterModel(
    AccountService accountService,
    SignInManager<IdentityUser> signInManager,
    ClinicClock clock) : PageModel
{
    public DateOnly ClinicToday => clock.Today;
    [BindProperty]
    public RegisterInput Input { get; set; } = new();

    public class RegisterInput
    {
        [Required, StringLength(50)]
        [Display(Name = "First Name")]
        public string FirstName { get; set; } = string.Empty;

        [Required, StringLength(50)]
        [Display(Name = "Last Name")]
        public string LastName { get; set; } = string.Empty;

        [Required, StringLength(100), EmailAddress]
        public string Email { get; set; } = string.Empty;

        [Required, StringLength(20)]
        [RegularExpression(@"^(?=(?:.*\d){7,})[+\d\s\-().]{7,20}$",
            ErrorMessage = "Enter a valid phone number (7 to 20 characters, at least 7 digits).")]
        public string Phone { get; set; } = string.Empty;

        [Required, NotInFutureDate]
        [Display(Name = "Date of Birth")]
        public DateOnly DateOfBirth { get; set; }

        [Required, DataType(DataType.Password)]
        [StringLength(100, MinimumLength = 6)]
        public string Password { get; set; } = string.Empty;

        [Required, DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
        [Display(Name = "Confirm Password")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await accountService.RegisterPatientAsync(new RegisterPatientRequest(
            Input.FirstName,
            Input.LastName,
            Input.Email,
            Input.Phone,
            Input.DateOfBirth,
            Input.Password));

        if (!result.Success || result.User is null)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not complete registration.");
            return Page();
        }

        await signInManager.SignInAsync(result.User, isPersistent: false);
        TempData["StatusMessage"] = "Account created and linked to your patient profile.";
        return RedirectToPage("/Index");
    }
}
