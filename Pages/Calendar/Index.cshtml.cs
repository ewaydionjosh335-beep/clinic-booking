using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Calendar;

[Authorize(Roles = Roles.AdminStaffOrDoctor)]
public class IndexModel(
    CalendarService calendarService,
    DoctorService doctorService) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string View { get; set; } = "day";

    [BindProperty(SupportsGet = true)]
    public DateOnly? Date { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? DoctorId { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool IncludeCancelled { get; set; }

    public CalendarViewData Calendar { get; private set; } = null!;
    public SelectList DoctorOptions { get; private set; } = null!;
    public bool IsDoctorView { get; private set; }
    public string ActiveViewKey => Calendar.Mode == CalendarViewMode.Week ? "week" : "day";

    public string RangeHeading =>
        Calendar.Mode == CalendarViewMode.Week
            ? Calendar.RangeStart.Month == Calendar.RangeEnd.Month
                ? $"{Calendar.RangeStart:MMMM d} – {Calendar.RangeEnd:d, yyyy}"
                : $"{Calendar.RangeStart:MMM d} – {Calendar.RangeEnd:MMM d, yyyy}"
            : Calendar.SelectedDate.ToString("dddd, MMMM d, yyyy");

    public async Task<IActionResult> OnGetAsync()
    {
        var mode = CalendarService.ParseViewMode(View);
        View = mode == CalendarViewMode.Week ? "week" : "day";

        int? restrictToDoctorId = null;
        var canBookFromSlots = true;

        if (!User.IsStaffOrAdmin())
        {
            var userId = User.GetUserId();
            var ownDoctor = userId is null ? null : await doctorService.GetByUserIdAsync(userId);
            if (ownDoctor is null)
            {
                return Forbid();
            }

            // Never trust a DoctorId query parameter for Doctor accounts.
            restrictToDoctorId = ownDoctor.Id;
            DoctorId = ownDoctor.Id;
            IsDoctorView = true;
            canBookFromSlots = false;
        }

        Calendar = await calendarService.GetCalendarAsync(
            mode: mode,
            date: Date,
            doctorId: DoctorId,
            includeCancelled: IncludeCancelled,
            restrictToDoctorId: restrictToDoctorId,
            canBookFromSlots: canBookFromSlots);

        Date = Calendar.SelectedDate;
        DoctorId = Calendar.SelectedDoctor?.Id;

        DoctorOptions = new SelectList(
            Calendar.ActiveDoctors.Select(d => new { d.Id, Label = $"{d.FullName} — {d.Specialization}" }),
            "Id",
            "Label",
            DoctorId);

        return Page();
    }
}
