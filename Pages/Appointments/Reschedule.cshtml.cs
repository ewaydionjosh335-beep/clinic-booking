using System.ComponentModel.DataAnnotations;
using System.Globalization;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Appointments;

[Authorize(Roles = Roles.AdminStaffOrPatient)]
public class RescheduleModel(
    AppointmentService appointmentService,
    AvailabilityService availabilityService,
    PatientService patientService,
    ClinicClock clock) : PageModel
{
    public Appointment Existing { get; private set; } = null!;
    public bool IsStaffOrAdmin { get; private set; }
    public bool ShowAvailability { get; private set; }
    public DateOnly SelectedDate { get; private set; }
    public List<TimeSlot> AvailableSlots { get; private set; } = [];
    public BookableSlotsResult? PatientSlotsResult { get; private set; }
    public int DurationMinutes { get; private set; }
    public DateOnly MinBookingDate => clock.Today;
    public DateOnly MaxBookingDate => clock.Today.AddDays(availabilityService.BookingWindowDays);
    public string NoticeLabel => AvailabilityService.FormatNoticeDuration(availabilityService.MinimumNoticeMinutes);
    public int BookingWindowDays => availabilityService.BookingWindowDays;

    [BindProperty]
    public int Id { get; set; }

    // Staff / Admin fields
    [BindProperty]
    [Display(Name = "New Start Time")]
    public DateTime StartTime { get; set; }

    [BindProperty]
    [Display(Name = "New End Time")]
    public DateTime EndTime { get; set; }

    // Patient slot-picker fields
    [BindProperty]
    [Display(Name = "New Date")]
    public DateOnly NewDate { get; set; }

    [BindProperty]
    [Display(Name = "Available Time Slot")]
    public string SelectedSlotStart { get; set; } = string.Empty;

    public async Task<IActionResult> OnGetAsync(int id, DateOnly? date = null)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        IsStaffOrAdmin = User.IsStaffOrAdmin();
        if (!IsStaffOrAdmin && !await IsOwnAppointmentAsync(appointment))
        {
            return Forbid();
        }

        if (!appointment.Status.IsActive())
        {
            TempData["ErrorMessage"] = "Only pending or confirmed appointments can be rescheduled.";
            return RedirectToPage("./Details", new { id });
        }

        if (!IsStaffOrAdmin && !appointmentService.CanModify(appointment, isStaffOrAdmin: false))
        {
            TempData["ErrorMessage"] = appointment.StartTime <= clock.Now
                ? "You can only reschedule future appointments."
                : $"You can only reschedule appointments at least {appointmentService.PatientModifyCutoffHours} hours before the scheduled time. Please contact the clinic.";
            return RedirectToPage("./Details", new { id });
        }

        Existing = appointment;
        Id = appointment.Id;
        DurationMinutes = GetAppointmentDurationMinutes(appointment);
        StartTime = appointment.StartTime;
        EndTime = appointment.EndTime;

        if (!IsStaffOrAdmin)
        {
            NewDate = date ?? DateOnly.FromDateTime(appointment.StartTime);
            if (NewDate < clock.Today)
            {
                NewDate = clock.Today;
            }
            await LoadPatientSlotsAsync(appointment);
        }

        return Page();
    }

    public async Task<IActionResult> OnGetSlotsAsync(int id, DateOnly date)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (!User.IsStaffOrAdmin() && !await IsOwnAppointmentAsync(appointment))
        {
            return Forbid();
        }

        var duration = GetAppointmentDurationMinutes(appointment);
        var result = await availabilityService.GetBookableSlotsAsync(
            appointment.DoctorId,
            date,
            duration,
            patientId: appointment.PatientId,
            excludeAppointmentId: id,
            enforceBookingWindow: true);

        return new JsonResult(new
        {
            available = result.IsAvailable,
            message = result.Message,
            slots = result.Slots.Select(s => new
            {
                value = s.Start.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
                label = $"{s.Start:HH:mm} – {s.End:HH:mm}"
            })
        });
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        // Always authorize against the route id, never a tampered hidden form Id.
        Id = id;
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        IsStaffOrAdmin = User.IsStaffOrAdmin();
        if (!IsStaffOrAdmin && !await IsOwnAppointmentAsync(appointment))
        {
            return Forbid();
        }

        Existing = appointment;
        DurationMinutes = GetAppointmentDurationMinutes(appointment);

        if (!IsStaffOrAdmin)
        {
            return await HandlePatientRescheduleAsync(appointment);
        }

        ModelState.Remove(nameof(NewDate));
        ModelState.Remove(nameof(SelectedSlotStart));

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await appointmentService.RescheduleAsync(
            id, StartTime, EndTime, isPatientActor: false, actor: User.GetActorLabel());
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not reschedule appointment.");
            if (result.IsConflict)
            {
                SelectedDate = DateOnly.FromDateTime(StartTime);
                AvailableSlots = await availabilityService.GetAvailableSlotsAsync(
                    appointment.DoctorId, SelectedDate, excludeAppointmentId: id);
                ShowAvailability = true;
            }
            return Page();
        }

        TempData["StatusMessage"] = "Appointment rescheduled.";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }
        return RedirectToPage("./Details", new { id });
    }

    private async Task<IActionResult> HandlePatientRescheduleAsync(Appointment appointment)
    {
        ModelState.Remove(nameof(StartTime));
        ModelState.Remove(nameof(EndTime));

        if (NewDate == default)
        {
            ModelState.AddModelError(nameof(NewDate), "Please choose a date.");
        }

        if (string.IsNullOrWhiteSpace(SelectedSlotStart) ||
            !DateTime.TryParseExact(SelectedSlotStart, "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var slotStart))
        {
            ModelState.AddModelError(nameof(SelectedSlotStart), "Please select an available time slot.");
            await LoadPatientSlotsAsync(appointment);
            return Page();
        }

        if (DateOnly.FromDateTime(slotStart) != NewDate)
        {
            ModelState.AddModelError(nameof(SelectedSlotStart), "Selected time slot does not match the chosen date.");
            await LoadPatientSlotsAsync(appointment);
            return Page();
        }

        var result = await appointmentService.RescheduleSlotAsync(
            appointment.Id,
            slotStart,
            isPatientActor: true,
            actor: User.GetActorLabel());

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not reschedule appointment.");
            SelectedSlotStart = string.Empty;
            await LoadPatientSlotsAsync(appointment);
            return Page();
        }

        TempData["StatusMessage"] = "Appointment rescheduled and returned to Pending confirmation.";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }

        return RedirectToPage("./Details", new { id = appointment.Id });
    }

    private async Task LoadPatientSlotsAsync(Appointment appointment)
    {
        PatientSlotsResult = await availabilityService.GetBookableSlotsAsync(
            appointment.DoctorId,
            NewDate,
            DurationMinutes,
            patientId: appointment.PatientId,
            excludeAppointmentId: appointment.Id,
            enforceBookingWindow: true);
    }

    private static int GetAppointmentDurationMinutes(Appointment appointment) =>
        appointment.ClinicService?.DurationMinutes
            ?? Math.Clamp((int)Math.Round((appointment.EndTime - appointment.StartTime).TotalMinutes),
                ClinicValidationService.MinDurationMinutes,
                ClinicValidationService.MaxDurationMinutes);

    private async Task<bool> IsOwnAppointmentAsync(Appointment appointment)
    {
        var userId = User.GetUserId();
        return userId is not null && await patientService.CanAccountAccessPatientAsync(userId, appointment.PatientId);
    }
}
