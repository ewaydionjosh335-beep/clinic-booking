using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Staff;

[Authorize(Roles = Roles.Admin)]
public class CreateModel(StaffService staffService) : PageModel
{
    [BindProperty]
    public CreateStaffInput Input { get; set; } = new();

    public class CreateStaffInput
    {
        [Required, StringLength(100), EmailAddress]
        public string Email { get; set; } = string.Empty;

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

        var result = await staffService.CreateAsync(Input.Email, Input.Password);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not create staff account.");
            return Page();
        }

        TempData["StatusMessage"] = $"Staff account {Input.Email.Trim()} created.";
        return RedirectToPage("./Index");
    }
}
