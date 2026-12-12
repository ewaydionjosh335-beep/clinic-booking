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
    DoctorService doctorService,
    ClinicClock clock) : PageModel
{
    [BindProperty]
    public Appointment Appointment { get; set; } = new();

    public SelectList? PatientOptions { get; private set; }
    public SelectList DoctorOptions { get; private set; } = null!;
    public bool IsStaffOrAdmin { get; private set; }
    public string? CurrentPatientName { get; private set; }
    public bool ShowAvailability { get; private set; }
    public string? SelectedDoctorName { get; private set; }
    public DateOnly SelectedDate { get; private set; }
    public List<TimeSlot> AvailableSlots { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        IsStaffOrAdmin = User.IsStaffOrAdmin();
        if (!IsStaffOrAdmin)
        {
            var ownPatient = await GetOwnPatientAsync();
            if (ownPatient is null)
            {
                return Forbid();
            }

            Appointment.PatientId = ownPatient.Id;
            CurrentPatientName = $"{ownPatient.FirstName} {ownPatient.LastName} ({ownPatient.Email})";
        }

        var nextDay = clock.Today.AddDays(1);
        if (nextDay.DayOfWeek == DayOfWeek.Sunday)
        {
            nextDay = nextDay.AddDays(1);
        }

        Appointment.StartTime = nextDay.ToDateTime(new TimeOnly(9, 0));
        Appointment.EndTime = nextDay.ToDateTime(new TimeOnly(9, 30));

        await LoadDropdownsAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        IsStaffOrAdmin = User.IsStaffOrAdmin();
        if (!IsStaffOrAdmin)
        {
            var ownPatient = await GetOwnPatientAsync();
            if (ownPatient is null)
            {
                return Forbid();
            }

            // Never trust a PatientId posted by a patient.
            Appointment.PatientId = ownPatient.Id;
            CurrentPatientName = $"{ownPatient.FirstName} {ownPatient.LastName} ({ownPatient.Email})";
            ModelState.Remove("Appointment.PatientId");
        }

        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync();
            return Page();
        }

        var result = await appointmentService.CreateAsync(Appointment, isPatientActor: !IsStaffOrAdmin);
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

    private async Task<Patient?> GetOwnPatientAsync()
    {
        var userId = User.GetUserId();
        return userId is null ? null : await patientService.GetByUserIdAsync(userId);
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
        if (IsStaffOrAdmin)
        {
            var patients = await patientService.GetAllAsync();
            PatientOptions = new SelectList(
                patients.Select(p => new { p.Id, Label = $"{p.FirstName} {p.LastName} ({p.Email})" }),
                "Id", "Label", Appointment.PatientId);
        }

        var doctors = await doctorService.GetActiveAsync();
        DoctorOptions = new SelectList(
            doctors.Select(d => new { d.Id, Label = $"{d.FullName} — {d.Specialization}" }),
            "Id", "Label", Appointment.DoctorId);
    }
}
