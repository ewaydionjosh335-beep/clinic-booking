using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Appointments;

public class CreateModel(
    AppointmentService appointmentService,
    PatientService patientService,
    DoctorService doctorService) : PageModel
{
    [BindProperty]
    public Appointment Appointment { get; set; } = new();

    public SelectList PatientOptions { get; private set; } = null!;
    public SelectList DoctorOptions { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        var nextDay = DateTime.Today.AddDays(1);
        if (nextDay.DayOfWeek == DayOfWeek.Sunday)
        {
            nextDay = nextDay.AddDays(1);
        }

        Appointment.StartTime = nextDay.AddHours(9);
        Appointment.EndTime = nextDay.AddHours(9).AddMinutes(30);

        await LoadDropdownsAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync();
            return Page();
        }

        var (success, error) = await appointmentService.CreateAsync(Appointment);
        if (!success)
        {
            ModelState.AddModelError(string.Empty, error ?? "Could not book appointment.");
            await LoadDropdownsAsync();
            return Page();
        }

        TempData["StatusMessage"] = "Appointment booked.";
        return RedirectToPage("./Index");
    }

    private async Task LoadDropdownsAsync()
    {
        var patients = await patientService.GetAllAsync();
        PatientOptions = new SelectList(
            patients.Select(p => new { p.Id, Label = $"{p.FirstName} {p.LastName} ({p.Email})" }),
            "Id", "Label", Appointment.PatientId);

        var doctors = await doctorService.GetActiveAsync();
        DoctorOptions = new SelectList(
            doctors.Select(d => new { d.Id, Label = $"{d.FullName} — {d.Specialization}" }),
            "Id", "Label", Appointment.DoctorId);
    }
}
