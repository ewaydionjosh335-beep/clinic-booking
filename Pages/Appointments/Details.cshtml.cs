using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Appointments;

public class DetailsModel(AppointmentService appointmentService) : PageModel
{
    public Appointment Appointment { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        Appointment = appointment;
        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(int id)
    {
        var (success, error) = await appointmentService.CancelAsync(id);
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment cancelled."
            : error;

        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        var (success, error) = await appointmentService.CompleteAsync(id);
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as completed."
            : error;

        return RedirectToPage("./Details", new { id });
    }
}
