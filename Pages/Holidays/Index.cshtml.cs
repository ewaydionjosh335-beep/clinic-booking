using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Holidays;

[Authorize(Roles = Roles.Admin)]
public class IndexModel(ScheduleService scheduleService, ClinicClock clock) : PageModel
{
    public List<ClinicHoliday> Holidays { get; private set; } = [];
    public Dictionary<int, int> AffectedCountsByHoliday { get; private set; } = [];
    public List<AffectedAppointmentInfo> AffectedAppointments { get; private set; } = [];

    [BindProperty]
    public HolidayFormInput NewHoliday { get; set; } = new();

    public class HolidayFormInput
    {
        [Required]
        public DateOnly Date { get; set; }

        [Required, StringLength(150)]
        public string Name { get; set; } = string.Empty;
    }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        NewHoliday = new HolidayFormInput { Date = clock.Today.AddDays(1) };
    }

    public async Task<IActionResult> OnPostAddAsync()
    {
        if (!ModelState.IsValid)
        {
            await LoadAsync();
            return Page();
        }

        var result = await scheduleService.AddClinicHolidayAsync(NewHoliday.Date, NewHoliday.Name);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not add clinic holiday.");
            await LoadAsync();
            return Page();
        }

        TempData["StatusMessage"] = $"Clinic holiday added for {NewHoliday.Date:yyyy-MM-dd}.";
        if (result.Affected.Count > 0)
        {
            TempData["WarningMessage"] =
                $"{result.Affected.Count} upcoming scheduled appointment(s) are booked on {NewHoliday.Date:yyyy-MM-dd}. " +
                "No appointments were cancelled — please review and reschedule or contact the affected patient(s) below.";
        }

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var (deleted, error) = await scheduleService.DeleteClinicHolidayAsync(id);
        TempData[deleted ? "StatusMessage" : "ErrorMessage"] = deleted
            ? "Clinic holiday removed."
            : error;

        return RedirectToPage("./Index");
    }

    private async Task LoadAsync()
    {
        Holidays = await scheduleService.GetClinicHolidaysAsync();
        AffectedCountsByHoliday = await scheduleService.GetAffectedCountsByHolidayAsync(Holidays);
        AffectedAppointments = await scheduleService.GetCurrentlyAffectedAppointmentsForHolidaysAsync();
    }
}
