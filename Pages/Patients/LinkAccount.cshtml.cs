using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

[Authorize(Roles = Roles.AdminOrStaff)]
public class LinkAccountModel(
    PatientService patientService,
    AccountService accountService) : PageModel
{
    public Patient Patient { get; private set; } = null!;

    [BindProperty]
    [DataType(DataType.Password)]
    public string? NewPassword { get; set; }

    [BindProperty]
    [EmailAddress]
    public string? ExistingUserEmail { get; set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        Patient = patient;
        ExistingUserEmail = patient.Email;
        return Page();
    }

    public async Task<IActionResult> OnPostCreateLoginAsync(int id)
    {
        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        Patient = patient;
        if (string.IsNullOrWhiteSpace(NewPassword))
        {
            ModelState.AddModelError(nameof(NewPassword), "Password is required.");
            return Page();
        }

        var result = await accountService.CreateAndLinkPatientLoginAsync(id, NewPassword);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not create and link login account.");
            return Page();
        }

        TempData["StatusMessage"] = $"Login account created and linked for {patient.FirstName} {patient.LastName}.";
        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostLinkExistingAsync(int id)
    {
        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        Patient = patient;
        if (string.IsNullOrWhiteSpace(ExistingUserEmail))
        {
            ModelState.AddModelError(nameof(ExistingUserEmail), "User email is required.");
            return Page();
        }

        var result = await accountService.LinkExistingUserToPatientAsync(id, ExistingUserEmail);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not link user account.");
            return Page();
        }

        TempData["StatusMessage"] = $"Linked login account ({ExistingUserEmail.Trim()}) to {patient.FirstName} {patient.LastName}.";
        return RedirectToPage("./Details", new { id });
    }
}
