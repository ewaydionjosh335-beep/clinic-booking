using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Appointments;

public class DetailsModel(
    AppointmentService appointmentService,
    PatientService patientService,
    ClinicClock clock) : PageModel
{
    public Appointment Appointment { get; private set; } = null!;
    public bool CanModify { get; private set; }
    public int PatientModifyCutoffHours => appointmentService.PatientModifyCutoffHours;
    public string ClinicTimeZoneId => clock.TimeZoneId;

    [BindProperty]
    public string DeclineReason { get; set; } = string.Empty;

    public DateTime ToClinicTime(DateTime utcTime) =>
        clock.ToClinicTime(new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)));

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (!await CanAccessAppointmentAsync(appointment))
        {
            return Forbid();
        }

        Appointment = appointment;
        CanModify = appointmentService.CanModify(appointment, User.IsStaffOrAdmin());
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.ConfirmAsync(id, actor: User.GetActorLabel());
        SetResultMessages(result, "Appointment confirmed.");
        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostDeclineAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.DeclineAsync(id, DeclineReason, actor: User.GetActorLabel());
        SetResultMessages(result, "Appointment request declined.");
        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostCancelAsync(int id)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (!await CanAccessAppointmentAsync(appointment))
        {
            return Forbid();
        }

        var result = await appointmentService.CancelAsync(
            id,
            isPatientActor: !User.IsStaffOrAdmin(),
            actor: User.GetActorLabel());
        SetResultMessages(result, "Appointment cancelled.");
        return RedirectToPage("./Details", new { id });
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

        return RedirectToPage("./Details", new { id });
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

        return RedirectToPage("./Details", new { id });
    }

    private void SetResultMessages(AppointmentResult result, string successMessage)
    {
        if (result.Success)
        {
            TempData["StatusMessage"] = successMessage;
            if (!string.IsNullOrEmpty(result.Warning))
            {
                TempData["WarningMessage"] = result.Warning;
            }
        }
        else
        {
            TempData["ErrorMessage"] = result.Error;
        }
    }

    private async Task<bool> CanAccessAppointmentAsync(Appointment appointment)
    {
        if (User.IsStaffOrAdmin())
        {
            return true;
        }

        var userId = User.GetUserId();
        var ownPatient = userId is null ? null : await patientService.GetByUserIdAsync(userId);
        return ownPatient is not null && appointment.PatientId == ownPatient.Id;
    }
}
