using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Appointments;

public class RescheduleModel(
    AppointmentService appointmentService,
    AvailabilityService availabilityService) : PageModel
{
    public Appointment Existing { get; private set; } = null!;
    public bool ShowAvailability { get; private set; }
    public DateOnly SelectedDate { get; private set; }
    public List<TimeSlot> AvailableSlots { get; private set; } = [];

    [BindProperty]
    public int Id { get; set; }

    [BindProperty, Required]
    [Display(Name = "New Start Time")]
    public DateTime StartTime { get; set; }

    [BindProperty, Required]
    [Display(Name = "New End Time")]
    public DateTime EndTime { get; set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (appointment.Status != AppointmentStatus.Scheduled)
        {
            TempData["ErrorMessage"] = "Only scheduled appointments can be rescheduled.";
            return RedirectToPage("./Details", new { id });
        }

        Existing = appointment;
        Id = appointment.Id;
        StartTime = appointment.StartTime;
        EndTime = appointment.EndTime;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var appointment = await appointmentService.GetByIdAsync(Id);
        if (appointment is null)
        {
            return NotFound();
        }

        Existing = appointment;

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await appointmentService.RescheduleAsync(Id, StartTime, EndTime);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not reschedule appointment.");
            if (result.IsConflict)
            {
                SelectedDate = DateOnly.FromDateTime(StartTime);
                AvailableSlots = await availabilityService.GetAvailableSlotsAsync(
                    appointment.DoctorId, SelectedDate, excludeAppointmentId: Id);
                ShowAvailability = true;
            }
            return Page();
        }

        TempData["StatusMessage"] = "Appointment rescheduled.";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }
        return RedirectToPage("./Details", new { id = Id });
    }
}
