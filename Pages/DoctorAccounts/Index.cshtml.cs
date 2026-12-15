using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.DoctorAccounts;

[Authorize(Roles = Roles.Admin)]
public class IndexModel(DoctorAccountService doctorAccountService) : PageModel
{
    public List<DoctorAccountDto> DoctorAccounts { get; private set; } = [];
    public int UnlinkedDoctorCount { get; private set; }

    public async Task OnGetAsync()
    {
        DoctorAccounts = await doctorAccountService.GetAllAsync();
        UnlinkedDoctorCount = (await doctorAccountService.GetUnlinkedDoctorsAsync()).Count;
    }

    public async Task<IActionResult> OnPostDeactivateAsync(string id)
    {
        var result = await doctorAccountService.DeactivateAsync(id, User.GetUserId());
        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? $"Doctor account {result.User?.Email} deactivated."
            : result.Error;

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostReactivateAsync(string id)
    {
        var result = await doctorAccountService.ReactivateAsync(id);
        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? $"Doctor account {result.User?.Email} reactivated."
            : result.Error;

        return RedirectToPage("./Index");
    }
}
