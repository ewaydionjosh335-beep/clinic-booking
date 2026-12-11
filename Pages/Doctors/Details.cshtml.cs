using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize(Roles = Roles.AdminOrStaff)]
public class DetailsModel(DoctorService doctorService) : PageModel
{
    public Doctor Doctor { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var doctor = await doctorService.GetByIdAsync(id);
        if (doctor is null)
        {
            return NotFound();
        }

        Doctor = doctor;
        return Page();
    }
}
