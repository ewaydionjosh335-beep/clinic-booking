using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Appointments;

public class EditModel(
    AppointmentService appointmentService,
    PatientService patientService,
    DoctorService doctorService) : PageModel
{
    [BindProperty]
    public Appointment Appointment { get; set; } = new();

    public DateTime OriginalStartTime { get; private set; }
    public DateTime OriginalEndTime { get; private set; }

    public SelectList PatientOptions { get; private set; } = null!;
    public SelectList DoctorOptions { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (appointment.Status != AppointmentStatus.Scheduled)
        {
            TempData["ErrorMessage"] = "Only scheduled appointments can be edited.";
            return RedirectToPage("./Details", new { id });
        }

        Appointment = appointment;
        OriginalStartTime = appointment.StartTime;
        OriginalEndTime = appointment.EndTime;
        await LoadDropdownsAsync(appointment.DoctorId);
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
            await LoadDropdownsAsync(existing.DoctorId);
            return Page();
        }

        var (success, error) = await appointmentService.UpdateAsync(Appointment);
        if (!success)
        {
            ModelState.AddModelError(string.Empty, error ?? "Could not update appointment.");
            await LoadDropdownsAsync(existing.DoctorId);
            return Page();
        }

        TempData["StatusMessage"] = "Appointment updated.";
        return RedirectToPage("./Details", new { id = Appointment.Id });
    }

    private async Task LoadDropdownsAsync(int currentDoctorId)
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
    }
}
