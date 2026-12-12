using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize(Roles = Roles.AdminOrStaff)]
public class DetailsModel(
    DoctorService doctorService,
    ScheduleService scheduleService,
    ClinicClock clock) : PageModel
{
    public Doctor Doctor { get; private set; } = null!;
    public bool HasCustomSchedule { get; private set; }
    public List<DoctorSchedule> WeeklySchedule { get; private set; } = [];
    public List<DoctorLeave> UpcomingLeaves { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var doctor = await doctorService.GetByIdAsync(id);
        if (doctor is null)
        {
            return NotFound();
        }

        Doctor = doctor;
        HasCustomSchedule = await scheduleService.HasCustomScheduleAsync(id);
        WeeklySchedule = await scheduleService.GetDoctorWeeklyScheduleAsync(id);
        var today = clock.Today;
        UpcomingLeaves = (await scheduleService.GetDoctorLeavesAsync(id))
            .Where(l => l.EndDate >= today)
            .ToList();
        return Page();
    }
}
