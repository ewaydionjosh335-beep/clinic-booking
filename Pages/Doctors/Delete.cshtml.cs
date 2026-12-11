using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize(Roles = Roles.Admin)]
public class DeleteModel(DoctorService doctorService) : PageModel
{
    public Doctor Doctor { get; private set; } = null!;
    public bool HasAppointments { get; private set; }
    public string? ErrorMessage { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var doctor = await doctorService.GetByIdAsync(id);
        if (doctor is null)
        {
            return NotFound();
        }

        Doctor = doctor;
        HasAppointments = await doctorService.HasAppointmentsAsync(id);
        if (HasAppointments)
        {
            ErrorMessage = "This doctor cannot be deleted because they have existing appointments.";
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        var doctor = await doctorService.GetByIdAsync(id);
        if (doctor is null)
        {
            return NotFound();
        }

        var (deleted, error) = await doctorService.DeleteAsync(id);
        if (!deleted)
        {
            Doctor = doctor;
            HasAppointments = await doctorService.HasAppointmentsAsync(id);
            ErrorMessage = error;
            return Page();
        }

        TempData["StatusMessage"] = $"Doctor {doctor.FullName} deleted.";
        return RedirectToPage("./Index");
    }
}
