using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages;

public class IndexModel(
    AppointmentService appointmentService,
    PatientService patientService,
    DoctorService doctorService) : PageModel
{
    public DateOnly Today { get; private set; }
    public List<Appointment> TodaysAppointments { get; private set; } = [];
    public int PatientCount { get; private set; }
    public int ActiveDoctorCount { get; private set; }
    public int? OwnPatientId { get; private set; }
    public bool IsStaffOrAdmin { get; private set; }

    public async Task OnGetAsync()
    {
        Today = DateOnly.FromDateTime(DateTime.Today);
        IsStaffOrAdmin = User.IsStaffOrAdmin();

        if (IsStaffOrAdmin)
        {
            TodaysAppointments = await appointmentService.GetAllAsync(date: Today);
            PatientCount = (await patientService.GetAllAsync()).Count;
            ActiveDoctorCount = (await doctorService.GetActiveAsync()).Count;
            return;
        }

        var userId = User.GetUserId();
        var ownPatient = userId is null ? null : await patientService.GetByUserIdAsync(userId);
        if (ownPatient is not null)
        {
            OwnPatientId = ownPatient.Id;
            TodaysAppointments = await appointmentService.GetAllAsync(date: Today, patientId: ownPatient.Id);
        }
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

        var result = await appointmentService.CancelAsync(id, isPatientActor: !isStaffOrAdmin);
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
