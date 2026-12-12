using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages;

public class IndexModel(
    AppointmentService appointmentService,
    PatientService patientService,
    DoctorService doctorService,
    StaffService staffService,
    ClinicClock clock) : PageModel
{
    public DateOnly Today { get; private set; }
    public bool IsAdmin { get; private set; }
    public bool IsStaffOrAdmin { get; private set; }

    // Admin / Staff dashboard data
    public List<Appointment> TodaysAppointments { get; private set; } = [];
    public List<Appointment> PendingAppointments { get; private set; } = [];
    public int PatientCount { get; private set; }
    public int ActiveDoctorCount { get; private set; }
    public int ActiveStaffCount { get; private set; }

    // Patient dashboard data
    public Patient? OwnPatient { get; private set; }
    public List<Appointment> UpcomingAppointments { get; private set; } = [];
    public List<Appointment> HistoryAppointments { get; private set; } = [];

    public bool CanModify(Appointment appointment) =>
        appointmentService.CanModify(appointment, User.IsStaffOrAdmin());

    public async Task OnGetAsync()
    {
        Today = clock.Today;
        IsAdmin = User.IsInRole(Roles.Admin);
        IsStaffOrAdmin = User.IsStaffOrAdmin();

        if (IsStaffOrAdmin)
        {
            TodaysAppointments = await appointmentService.GetAllAsync(date: Today);
            PendingAppointments = await appointmentService.GetPendingAsync();
            PatientCount = (await patientService.GetAllAsync()).Count;
            ActiveDoctorCount = (await doctorService.GetActiveAsync()).Count;
            if (IsAdmin)
            {
                ActiveStaffCount = await staffService.GetActiveCountAsync();
            }
            return;
        }

        var userId = User.GetUserId();
        OwnPatient = userId is null ? null : await patientService.GetByUserIdAsync(userId);
        if (OwnPatient is null)
        {
            return;
        }

        var allOwn = await appointmentService.GetAllAsync(patientId: OwnPatient.Id);
        var now = clock.Now;
        UpcomingAppointments = allOwn
            .Where(a => a.Status.IsActive() && a.StartTime > now)
            .OrderBy(a => a.StartTime)
            .ToList();
        HistoryAppointments = allOwn
            .Where(a => !a.Status.IsActive() || a.StartTime <= now)
            .OrderByDescending(a => a.StartTime)
            .ToList();
    }

    public async Task<IActionResult> OnPostConfirmAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.ConfirmAsync(id, actor: User.GetActorLabel());
        if (result.Success)
        {
            TempData["StatusMessage"] = "Appointment confirmed.";
            if (!string.IsNullOrEmpty(result.Warning))
            {
                TempData["WarningMessage"] = result.Warning;
            }
        }
        else
        {
            TempData["ErrorMessage"] = result.Error;
        }

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var (success, error) = await appointmentService.CompleteAsync(id, actor: User.GetActorLabel());
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as completed."
            : error;

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostMarkNoShowAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var (success, error) = await appointmentService.MarkNoShowAsync(id, actor: User.GetActorLabel());
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as No-Show."
            : error;

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostCancelAsync(int id)
    {
        var isStaffOrAdmin = User.IsStaffOrAdmin();
        if (!isStaffOrAdmin)
        {
            var appointment = await appointmentService.GetByIdAsync(id);
            if (appointment is null)
            {
                return NotFound();
            }

            var userId = User.GetUserId();
            var ownPatient = userId is null ? null : await patientService.GetByUserIdAsync(userId);
            if (ownPatient is null || appointment.PatientId != ownPatient.Id)
            {
                return Forbid();
            }
        }

        var result = await appointmentService.CancelAsync(
            id,
            isPatientActor: !isStaffOrAdmin,
            actor: User.GetActorLabel());
        if (result.Success)
        {
            TempData["StatusMessage"] = "Appointment cancelled.";
            if (!string.IsNullOrEmpty(result.Warning))
            {
                TempData["WarningMessage"] = result.Warning;
            }
        }
        else
        {
            TempData["ErrorMessage"] = result.Error;
        }

        return RedirectToPage("./Index");
    }
}
