using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Packages;

[Authorize(Roles = Roles.Admin)]
public class TemplatesModel(PackageService packageService) : PageModel
{
    public List<PackageTemplate> Templates { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Templates = await packageService.GetAllTemplatesAsync();
    }

    public async Task<IActionResult> OnPostToggleActiveAsync(int id, bool activate)
    {
        var result = await packageService.SetTemplateActiveAsync(id, activate);
        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? (activate ? "Package template activated." : "Package template deactivated.")
            : result.Error;

        return RedirectToPage("./Templates");
    }
}
