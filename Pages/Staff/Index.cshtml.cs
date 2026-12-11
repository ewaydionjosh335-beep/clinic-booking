using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Staff;

[Authorize(Roles = Roles.Admin)]
public class IndexModel(StaffService staffService) : PageModel
{
    public List<StaffAccountDto> StaffAccounts { get; private set; } = [];

    public async Task OnGetAsync()
    {
        StaffAccounts = await staffService.GetAllAsync();
    }

    public async Task<IActionResult> OnPostDeactivateAsync(string id)
    {
        var result = await staffService.DeactivateAsync(id, User.GetUserId());
        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? $"Staff account {result.User?.Email} deactivated."
            : result.Error;

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostReactivateAsync(string id)
    {
        var result = await staffService.ReactivateAsync(id);
        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? $"Staff account {result.User?.Email} reactivated."
            : result.Error;

        return RedirectToPage("./Index");
    }
}
