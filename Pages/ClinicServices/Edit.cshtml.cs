using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.ClinicServices;

[Authorize(Roles = Roles.Admin)]
public class EditModel(ClinicServiceCatalog serviceCatalog) : PageModel
{
    [BindProperty]
    public ClinicService Service { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var service = await serviceCatalog.GetByIdAsync(id);
        if (service is null)
        {
            return NotFound();
        }

        Service = service;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        Service.Id = id;
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await serviceCatalog.UpdateAsync(Service);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not update service.");
            return Page();
        }

        TempData["StatusMessage"] = $"Service \"{Service.Name}\" updated.";
        return RedirectToPage("./Index");
    }
}
