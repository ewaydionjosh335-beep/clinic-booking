using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Appointments;

public class CreateModel(
    AppointmentService appointmentService,
    AvailabilityService availabilityService,
    PatientService patientService,
    DoctorService doctorService) : PageModel
{
    [BindProperty]
    public Appointment Appointment { get; set; } = new();

    public SelectList PatientOptions { get; private set; } = null!;
    public SelectList DoctorOptions { get; private set; } = null!;
    public bool ShowAvailability { get; private set; }
    public string? SelectedDoctorName { get; private set; }
    public DateOnly SelectedDate { get; private set; }
    public List<TimeSlot> AvailableSlots { get; private set; } = [];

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

        var result = await appointmentService.CreateAsync(Appointment);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not book appointment.");
            if (result.IsConflict)
            {
                await LoadAvailabilityAsync();
            }
            await LoadDropdownsAsync();
            return Page();
        }

        TempData["StatusMessage"] = "Appointment booked.";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }
        return RedirectToPage("./Index");
    }

    private async Task LoadAvailabilityAsync()
    {
        var doctor = await doctorService.GetByIdAsync(Appointment.DoctorId);
        SelectedDoctorName = doctor?.FullName ?? $"Doctor #{Appointment.DoctorId}";
        SelectedDate = DateOnly.FromDateTime(Appointment.StartTime);
        AvailableSlots = await availabilityService.GetAvailableSlotsAsync(Appointment.DoctorId, SelectedDate);
        ShowAvailability = true;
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
