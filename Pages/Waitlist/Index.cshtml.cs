using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Waitlist;

[Authorize(Roles = Roles.Patient)]
public class IndexModel(
    WaitlistService waitlistService,
    PatientService patientService,
    ClinicClock clock) : PageModel
{
    public List<WaitlistEntry> Entries { get; private set; } = [];
    public bool HasDependents { get; private set; }
    public string ClinicTimeZoneId => clock.IanaTimeZoneId;

    public DateTime ToClinicTime(DateTime utcTime) =>
        clock.ToClinicTime(new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)));

    public async Task<IActionResult> OnGetAsync()
    {
        var userId = User.GetUserId();
        if (userId is null)
        {
            return Forbid();
        }

        var patients = await patientService.GetAccountPatientsAsync(userId);
        if (patients.Count == 0)
        {
            return Forbid();
        }

        HasDependents = patients.Count > 1;
        Entries = await waitlistService.GetForPatientsAsync(patients.Select(p => p.Id).ToList());
        return Page();
    }

    public async Task<IActionResult> OnPostLeaveAsync(int id)
    {
        var userId = User.GetUserId();
        if (userId is null)
        {
            return Forbid();
        }

        var patientIds = await patientService.GetAccountPatientIdsAsync(userId);
        var (success, forbidden, error) = await waitlistService.LeaveAsync(id, patientIds);
        if (forbidden)
        {
            return Forbid();
        }

        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "You have left the waitlist for that date."
            : error;

        return RedirectToPage("./Index");
    }
}
