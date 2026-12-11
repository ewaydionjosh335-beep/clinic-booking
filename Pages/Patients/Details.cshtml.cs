using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

public class DetailsModel(PatientService patientService) : PageModel
{
    public Patient Patient { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        Patient = patient;
        return Page();
    }
}
