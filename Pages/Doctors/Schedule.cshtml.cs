using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize(Roles = Roles.Admin)]
public class ScheduleModel(
    DoctorService doctorService,
    ScheduleService scheduleService,
    ClinicClock clock) : PageModel
{
    public Doctor Doctor { get; private set; } = null!;
    public bool HasCustomSchedule { get; private set; }
    public List<DoctorLeave> Leaves { get; private set; } = [];
    public Dictionary<int, int> AffectedCountsByLeave { get; private set; } = [];
    public List<AffectedAppointmentInfo> AffectedAppointments { get; private set; } = [];
    public string ClinicTimeZoneId => clock.TimeZoneId;

    [BindProperty]
    public List<DayScheduleInput> Days { get; set; } = [];

    [BindProperty]
    public LeaveFormInput NewLeave { get; set; } = new();

    public class DayScheduleInput
    {
        public DayOfWeek DayOfWeek { get; set; }
        public bool IsWorkingDay { get; set; }
        public TimeOnly? StartTime { get; set; }
        public TimeOnly? EndTime { get; set; }
        public TimeOnly? BreakStartTime { get; set; }
        public TimeOnly? BreakEndTime { get; set; }
    }

    public class LeaveFormInput
    {
        [Required]
        [Display(Name = "Start Date")]
        public DateOnly StartDate { get; set; }

        [Required]
        [Display(Name = "End Date")]
        public DateOnly EndDate { get; set; }

        [Required, StringLength(200)]
        public string Reason { get; set; } = string.Empty;
    }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (!await LoadDoctorContextAsync(id))
        {
            return NotFound();
        }

        await LoadScheduleFormAsync(id);
        var defaultDate = clock.Today.AddDays(1);
        NewLeave = new LeaveFormInput
        {
            StartDate = defaultDate,
            EndDate = defaultDate
        };
        return Page();
    }

    public async Task<IActionResult> OnPostSaveScheduleAsync(int id)
    {
        if (!await LoadDoctorContextAsync(id))
        {
            return NotFound();
        }

        // Only validate weekly schedule fields on this handler (drop NewLeave and fallback keys).
        foreach (var key in ModelState.Keys.Where(k => !k.StartsWith($"{nameof(Days)}[", StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }

        var inputs = new List<DoctorDayScheduleInput>(Days.Count);
        foreach (var day in Days)
        {
            if (day.IsWorkingDay && (!day.StartTime.HasValue || !day.EndTime.HasValue))
            {
                ModelState.AddModelError(string.Empty, $"{day.DayOfWeek}: Start time and end time are required for working days.");
                continue;
            }

            inputs.Add(new DoctorDayScheduleInput(
                day.DayOfWeek,
                day.IsWorkingDay,
                day.StartTime ?? ScheduleService.ClinicOpen,
                day.EndTime ?? ScheduleService.ClinicClose,
                day.BreakStartTime,
                day.BreakEndTime));
        }

        if (!ModelState.IsValid)
        {
            var defaultDate = clock.Today.AddDays(1);
            NewLeave = new LeaveFormInput { StartDate = defaultDate, EndDate = defaultDate };
            return Page();
        }

        var result = await scheduleService.SaveDoctorScheduleAsync(id, inputs);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not save doctor schedule.");
            var defaultDate = clock.Today.AddDays(1);
            NewLeave = new LeaveFormInput { StartDate = defaultDate, EndDate = defaultDate };
            return Page();
        }

        TempData["StatusMessage"] = $"Weekly schedule saved for {Doctor.FullName}.";
        if (result.Affected.Count > 0)
        {
            TempData["WarningMessage"] =
                $"{result.Affected.Count} upcoming scheduled appointment(s) are affected by this schedule change. " +
                "No appointments were cancelled — please review and reschedule or contact the affected patient(s) below.";
        }

        return RedirectToPage("./Schedule", new { id });
    }

    public async Task<IActionResult> OnPostAddLeaveAsync(int id)
    {
        if (!await LoadDoctorContextAsync(id))
        {
            return NotFound();
        }

        await LoadScheduleFormAsync(id);

        // Only validate NewLeave fields on this handler.
        foreach (var key in ModelState.Keys.Where(k => !k.StartsWith(nameof(NewLeave), StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await scheduleService.AddDoctorLeaveAsync(id, NewLeave.StartDate, NewLeave.EndDate, NewLeave.Reason);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not add doctor leave.");
            return Page();
        }

        TempData["StatusMessage"] = $"Leave recorded for {Doctor.FullName}.";
        if (result.Affected.Count > 0)
        {
            TempData["WarningMessage"] =
                $"{result.Affected.Count} upcoming scheduled appointment(s) fall during this leave. " +
                "No appointments were cancelled — please review and reschedule or contact the affected patient(s) below.";
        }

        return RedirectToPage("./Schedule", new { id });
    }

    public async Task<IActionResult> OnPostDeleteLeaveAsync(int id, int leaveId)
    {
        var doctor = await doctorService.GetByIdAsync(id);
        if (doctor is null)
        {
            return NotFound();
        }

        var (deleted, error) = await scheduleService.DeleteDoctorLeaveAsync(leaveId, id);
        TempData[deleted ? "StatusMessage" : "ErrorMessage"] = deleted
            ? "Leave entry removed."
            : error;

        return RedirectToPage("./Schedule", new { id });
    }

    private async Task<bool> LoadDoctorContextAsync(int id)
    {
        var doctor = await doctorService.GetByIdAsync(id);
        if (doctor is null)
        {
            return false;
        }

        Doctor = doctor;
        HasCustomSchedule = await scheduleService.HasCustomScheduleAsync(id);
        Leaves = await scheduleService.GetDoctorLeavesAsync(id);
        AffectedCountsByLeave = await scheduleService.GetAffectedCountsByLeaveAsync(id, Leaves);
        AffectedAppointments = await scheduleService.GetCurrentlyAffectedAppointmentsForDoctorAsync(id);
        return true;
    }

    private async Task LoadScheduleFormAsync(int id)
    {
        var weekly = await scheduleService.GetDoctorWeeklyScheduleAsync(id);
        Days = weekly.Select(s => new DayScheduleInput
        {
            DayOfWeek = s.DayOfWeek,
            IsWorkingDay = s.IsWorkingDay,
            StartTime = s.StartTime,
            EndTime = s.EndTime,
            BreakStartTime = s.BreakStartTime,
            BreakEndTime = s.BreakEndTime
        }).ToList();
    }
}
