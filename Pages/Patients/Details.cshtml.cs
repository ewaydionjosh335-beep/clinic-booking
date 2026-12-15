using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

[Authorize(Roles = Roles.AdminStaffOrPatient)]
public class DetailsModel(PatientService patientService) : PageModel
{
    public Patient Patient { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            var userId = User.GetUserId();
            if (userId is null || !await patientService.CanAccountAccessPatientAsync(userId, id))
            {
                return Forbid();
            }

            var ownedPatient = await patientService.GetByIdAsync(id);
            if (ownedPatient is null)
            {
                return NotFound();
            }

            Patient = ownedPatient;
            return Page();
        }

        var patient = await patientService.GetByIdAsync(id);
        if (patient is null)
        {
            return NotFound();
        }

        Patient = patient;
        return Page();
    }
}
