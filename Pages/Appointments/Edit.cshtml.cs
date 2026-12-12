using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Appointments;

[Authorize(Roles = Roles.AdminOrStaff)]
public class EditModel(
    AppointmentService appointmentService,
    AvailabilityService availabilityService,
    PatientService patientService,
    DoctorService doctorService,
    ClinicServiceCatalog serviceCatalog) : PageModel
{
    [BindProperty]
    public Appointment Appointment { get; set; } = new();

    public DateTime OriginalStartTime { get; private set; }
    public DateTime OriginalEndTime { get; private set; }
    public SelectList PatientOptions { get; private set; } = null!;
    public SelectList DoctorOptions { get; private set; } = null!;
    public SelectList ServiceOptions { get; private set; } = null!;
    public bool ShowAvailability { get; private set; }
    public string? SelectedDoctorName { get; private set; }
    public DateOnly SelectedDate { get; private set; }
    public List<TimeSlot> AvailableSlots { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (!appointment.Status.IsActive())
        {
            TempData["ErrorMessage"] = "Only pending or confirmed appointments can be edited.";
            return RedirectToPage("./Details", new { id });
        }

        Appointment = appointment;
        OriginalStartTime = appointment.StartTime;
        OriginalEndTime = appointment.EndTime;
        await LoadDropdownsAsync(appointment.DoctorId, appointment.ClinicServiceId);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var existing = await appointmentService.GetByIdAsync(Appointment.Id);
        if (existing is null)
        {
            return NotFound();
        }

        OriginalStartTime = existing.StartTime;
        OriginalEndTime = existing.EndTime;

        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync(existing.DoctorId, existing.ClinicServiceId);
            return Page();
        }

        var result = await appointmentService.UpdateAsync(Appointment, actor: User.GetActorLabel());
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not update appointment.");
            if (result.IsConflict)
            {
                var doctor = await doctorService.GetByIdAsync(Appointment.DoctorId);
                SelectedDoctorName = doctor?.FullName ?? $"Doctor #{Appointment.DoctorId}";
                SelectedDate = DateOnly.FromDateTime(Appointment.StartTime);
                AvailableSlots = await availabilityService.GetAvailableSlotsAsync(
                    Appointment.DoctorId, SelectedDate, excludeAppointmentId: Appointment.Id);
                ShowAvailability = true;
            }
            await LoadDropdownsAsync(existing.DoctorId, existing.ClinicServiceId);
            return Page();
        }

        TempData["StatusMessage"] = "Appointment updated.";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }
        return RedirectToPage("./Details", new { id = Appointment.Id });
    }

    private async Task LoadDropdownsAsync(int currentDoctorId, int? currentServiceId)
    {
        var patients = await patientService.GetAllAsync();
        PatientOptions = new SelectList(
            patients.Select(p => new { p.Id, Label = $"{p.FirstName} {p.LastName} ({p.Email})" }),
            "Id", "Label", Appointment.PatientId);

        var doctors = await doctorService.GetActiveAsync();
        if (doctors.All(d => d.Id != currentDoctorId))
        {
            var currentDoctor = await doctorService.GetByIdAsync(currentDoctorId);
            if (currentDoctor is not null)
            {
                doctors.Add(currentDoctor);
            }
        }

        DoctorOptions = new SelectList(
            doctors.OrderBy(d => d.FullName).Select(d => new
            {
                d.Id,
                Label = d.IsActive
                    ? $"{d.FullName} — {d.Specialization}"
                    : $"{d.FullName} — {d.Specialization} (Inactive)"
            }),
            "Id", "Label", Appointment.DoctorId);

        var services = await serviceCatalog.GetActiveAsync();
        if (currentServiceId.HasValue && services.All(s => s.Id != currentServiceId.Value))
        {
            var currentService = await serviceCatalog.GetByIdAsync(currentServiceId.Value);
            if (currentService is not null)
            {
                services.Add(currentService);
            }
        }

        ServiceOptions = new SelectList(
            services.OrderBy(s => s.Name).Select(s => new
            {
                s.Id,
                Label = s.IsActive
                    ? $"{s.Name} ({s.DurationMinutes} min)"
                    : $"{s.Name} ({s.DurationMinutes} min, Inactive)"
            }),
            "Id", "Label", Appointment.ClinicServiceId);
    }
}
