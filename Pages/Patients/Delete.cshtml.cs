using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

[Authorize(Roles = Roles.AdminOrStaff)]
public class DeleteModel(PatientService patientService) : PageModel
{
    public Patient Patient { get; private set; } = null!;
    public bool HasAppointments { get; private set; }
    public string? ErrorMessage { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        Patient = patient;
        HasAppointments = await patientService.HasAppointmentsAsync(id);
        if (HasAppointments)
        {
            ErrorMessage = "This patient cannot be deleted because they have existing appointments.";
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        var (deleted, error) = await patientService.DeleteAsync(id);
        if (!deleted)
        {
            Patient = patient;
            HasAppointments = await patientService.HasAppointmentsAsync(id);
            ErrorMessage = error;
            return Page();
        }

        TempData["StatusMessage"] = $"Patient {patient.FirstName} {patient.LastName} deleted.";
        return RedirectToPage("./Index");
    }
}
