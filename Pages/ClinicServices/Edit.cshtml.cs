using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.ClinicServices;

[Authorize(Roles = Roles.Admin)]
public class EditModel(
    ClinicServiceCatalog serviceCatalog,
    DoctorService? doctorService = null,
    AvailabilityService? availabilityService = null) : PageModel
{
    [BindProperty]
    public ClinicService Service { get; set; } = new();

    [BindProperty]
    public List<int> SelectedDoctorIds { get; set; } = [];

    public List<Doctor> AllDoctors { get; private set; } = [];
    public string DefaultNoticeLabel => availabilityService is null
        ? "clinic default"
        : AvailabilityService.FormatNoticeDuration(availabilityService.MinimumNoticeMinutes);
    public int DefaultMaxAdvanceDays => availabilityService?.BookingWindowDays ?? 60;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var service = await serviceCatalog.GetByIdAsync(id);
        if (service is null)
        {
            return NotFound();
        }

        Service = service;
        SelectedDoctorIds = service.ServiceDoctors.Select(sd => sd.DoctorId).ToList();
        await LoadDoctorsAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        Service.Id = id;
        if (!ModelState.IsValid)
        {
            await LoadDoctorsAsync();
            return Page();
        }

        var result = await serviceCatalog.UpdateAsync(Service, SelectedDoctorIds);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not update service.");
            await LoadDoctorsAsync();
            return Page();
        }

        TempData["StatusMessage"] = $"Service \"{Service.Name}\" updated.";
        return RedirectToPage("./Index");
    }

    private async Task LoadDoctorsAsync()
    {
        AllDoctors = doctorService is null ? [] : await doctorService.GetAllAsync();
    }
}
