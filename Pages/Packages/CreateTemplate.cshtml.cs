using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Packages;

[Authorize(Roles = Roles.Admin)]
public class CreateTemplateModel(
    PackageService packageService,
    ClinicServiceCatalog serviceCatalog) : PageModel
{
    [BindProperty]
    public PackageTemplate Template { get; set; } = new()
    {
        TotalSessions = 5,
        ValidityDays = 90,
        IsActive = true
    };

    [BindProperty]
    public List<int> SelectedServiceIds { get; set; } = [];

    public List<ClinicService> AllServices { get; private set; } = [];

    public async Task OnGetAsync()
    {
        AllServices = await serviceCatalog.GetAllAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            AllServices = await serviceCatalog.GetAllAsync();
            return Page();
        }

        var result = await packageService.CreateTemplateAsync(Template, SelectedServiceIds);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not create package template.");
            AllServices = await serviceCatalog.GetAllAsync();
            return Page();
        }

        TempData["StatusMessage"] = $"Package template \"{Template.Name}\" created.";
        return RedirectToPage("./Templates");
    }
}
