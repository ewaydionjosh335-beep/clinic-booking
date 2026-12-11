using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Patients;

[Authorize(Roles = Roles.AdminOrStaff)]
public class IndexModel(PatientService patientService) : PageModel
{
    public List<Patient> Patients { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    public async Task OnGetAsync()
    {
        Patients = await patientService.GetAllAsync(Search);
    }
}
