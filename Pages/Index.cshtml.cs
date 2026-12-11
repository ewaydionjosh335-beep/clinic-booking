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

    public async Task OnGetAsync()
    {
        Today = DateOnly.FromDateTime(DateTime.Today);
        TodaysAppointments = await appointmentService.GetAllAsync(date: Today);
        PatientCount = (await patientService.GetAllAsync()).Count;
        ActiveDoctorCount = (await doctorService.GetActiveAsync()).Count;
    }

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        var (success, error) = await appointmentService.CompleteAsync(id);
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as completed."
            : error;

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostCancelAsync(int id)
    {
        var result = await appointmentService.CancelAsync(id);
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
