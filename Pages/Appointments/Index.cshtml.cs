using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Appointments;

public class IndexModel(AppointmentService appointmentService, DoctorService doctorService) : PageModel
{
    public List<Appointment> Appointments { get; private set; } = [];
    public SelectList DoctorOptions { get; private set; } = null!;

    [BindProperty(SupportsGet = true)]
    public DateOnly? Date { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? DoctorId { get; set; }

    [BindProperty(SupportsGet = true)]
    public AppointmentStatus? Status { get; set; }

    public bool HasFilters => Date.HasValue || DoctorId.HasValue || Status.HasValue;

    public async Task OnGetAsync()
    {
        var doctors = await doctorService.GetAllAsync();
        DoctorOptions = new SelectList(doctors, nameof(Doctor.Id), nameof(Doctor.FullName), DoctorId);
        Appointments = await appointmentService.GetAllAsync(Date, DoctorId, Status);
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

        return RedirectToPage("./Index", new { Date = Date?.ToString("yyyy-MM-dd"), DoctorId, Status });
    }

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        var (success, error) = await appointmentService.CompleteAsync(id);
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as completed."
            : error;

        return RedirectToPage("./Index", new { Date = Date?.ToString("yyyy-MM-dd"), DoctorId, Status });
    }
}
