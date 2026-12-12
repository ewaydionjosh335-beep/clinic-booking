using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Appointments;

public class DetailsModel(
    AppointmentService appointmentService,
    PatientService patientService) : PageModel
{
    public Appointment Appointment { get; private set; } = null!;
    public bool CanModify { get; private set; }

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

        var result = await appointmentService.CancelAsync(id, isPatientActor: !User.IsStaffOrAdmin());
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

        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var (success, error) = await appointmentService.CompleteAsync(id);
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as completed."
            : error;

        return RedirectToPage("./Details", new { id });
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
