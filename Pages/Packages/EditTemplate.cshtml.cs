using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Packages;

[Authorize(Roles = Roles.Admin)]
public class EditTemplateModel(
    PackageService packageService,
    ClinicServiceCatalog serviceCatalog) : PageModel
{
    [BindProperty]
    public PackageTemplate Template { get; set; } = new();

    [BindProperty]
    public List<int> SelectedServiceIds { get; set; } = [];

    public List<ClinicService> AllServices { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var existing = await packageService.GetTemplateByIdAsync(id);
        if (existing is null)
        {
            return NotFound();
        }

        Template = existing;
        SelectedServiceIds = existing.CoveredServices.Select(cs => cs.ClinicServiceId).ToList();
        AllServices = await serviceCatalog.GetAllAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        Template.Id = id;
        if (!ModelState.IsValid)
        {
            AllServices = await serviceCatalog.GetAllAsync();
            return Page();
        }

        var result = await packageService.UpdateTemplateAsync(Template, SelectedServiceIds);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not update package template.");
            AllServices = await serviceCatalog.GetAllAsync();
            return Page();
        }

        TempData["StatusMessage"] = $"Package template \"{Template.Name}\" updated.";
        return RedirectToPage("./Templates");
    }
}
