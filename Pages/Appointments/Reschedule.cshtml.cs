using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Appointments;

public class RescheduleModel(AppointmentService appointmentService) : PageModel
{
    public Appointment Existing { get; private set; } = null!;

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

        var (success, error) = await appointmentService.RescheduleAsync(Id, StartTime, EndTime);
        if (!success)
        {
            ModelState.AddModelError(string.Empty, error ?? "Could not reschedule appointment.");
            return Page();
        }

        TempData["StatusMessage"] = "Appointment rescheduled.";
        return RedirectToPage("./Details", new { id = Id });
    }
}
