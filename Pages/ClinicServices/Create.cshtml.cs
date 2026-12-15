using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.ClinicServices;

[Authorize(Roles = Roles.Admin)]
public class CreateModel(
    ClinicServiceCatalog serviceCatalog,
    DoctorService? doctorService = null,
    AvailabilityService? availabilityService = null) : PageModel
{
    [BindProperty]
    public ClinicService Service { get; set; } = new() { DurationMinutes = 30, IsActive = true, AllowPatientSelfBooking = true };

    [BindProperty]
    public List<int> SelectedDoctorIds { get; set; } = [];

    public List<Doctor> AllDoctors { get; private set; } = [];
    public string DefaultNoticeLabel => availabilityService is null
        ? "clinic default"
        : AvailabilityService.FormatNoticeDuration(availabilityService.MinimumNoticeMinutes);
    public int DefaultMaxAdvanceDays => availabilityService?.BookingWindowDays ?? 60;

    public async Task OnGetAsync()
    {
        await LoadDoctorsAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            await LoadDoctorsAsync();
            return Page();
        }

        var result = await serviceCatalog.CreateAsync(Service, SelectedDoctorIds);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not create service.");
            await LoadDoctorsAsync();
            return Page();
        }

        TempData["StatusMessage"] = $"Service \"{Service.Name}\" added.";
        return RedirectToPage("./Index");
    }

    private async Task LoadDoctorsAsync()
    {
        AllDoctors = doctorService is null ? [] : await doctorService.GetAllAsync();
    }
}
