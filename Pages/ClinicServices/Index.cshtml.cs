using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.ClinicServices;

[Authorize(Roles = Roles.Admin)]
public class IndexModel(ClinicServiceCatalog serviceCatalog) : PageModel
{
    public List<ClinicService> Services { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Services = await serviceCatalog.GetAllAsync();
    }

    public async Task<IActionResult> OnPostToggleActiveAsync(int id, bool activate)
    {
        var result = await serviceCatalog.SetActiveAsync(id, activate);
        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? activate ? "Service activated." : "Service deactivated."
            : result.Error;

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var (deleted, error) = await serviceCatalog.DeleteAsync(id);
        TempData[deleted ? "StatusMessage" : "ErrorMessage"] = deleted
            ? "Service deleted."
            : error;

        return RedirectToPage("./Index");
    }
}
