using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.ClinicServices;

[Authorize(Roles = Roles.Admin)]
public class CreateModel(ClinicServiceCatalog serviceCatalog) : PageModel
{
    [BindProperty]
    public ClinicService Service { get; set; } = new() { DurationMinutes = 30, IsActive = true };

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await serviceCatalog.CreateAsync(Service);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not create service.");
            return Page();
        }

        TempData["StatusMessage"] = $"Service \"{Service.Name}\" added.";
        return RedirectToPage("./Index");
    }
}
