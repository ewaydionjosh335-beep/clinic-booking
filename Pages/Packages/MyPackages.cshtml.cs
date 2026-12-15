using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Packages;

[Authorize(Roles = Roles.Patient)]
public class MyPackagesModel(
    PackageService packageService,
    PatientService patientService,
    ClinicClock clock) : PageModel
{
    public List<Patient> AccountPatients { get; private set; } = [];
    public List<PatientPackage> Packages { get; private set; } = [];
    public DateOnly ClinicToday => clock.Today;

    public async Task OnGetAsync()
    {
        var userId = User.GetUserId();
        AccountPatients = userId is null ? [] : await patientService.GetAccountPatientsAsync(userId);
        Packages = await packageService.GetForPatientsAsync(AccountPatients.Select(p => p.Id).ToList());
    }
}
