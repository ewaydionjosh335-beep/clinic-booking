using System.Text;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Appointments;

public class DetailsModel(
    AppointmentService appointmentService,
    PatientService patientService,
    ClinicClock clock,
    DoctorService? doctorService = null,
    IcsCalendarService? icsCalendarService = null,
    FeedbackService? feedbackService = null,
    TelehealthService? telehealthService = null) : PageModel
{
    private readonly IcsCalendarService _icsCalendarService = icsCalendarService ?? new IcsCalendarService(clock);
    public Appointment Appointment { get; private set; } = null!;
    public bool CanModify { get; private set; }
    public bool IsDoctor { get; private set; }
    public bool CanCheckIn { get; private set; }
    public bool CanStartConsultation { get; private set; }
    public bool CanComplete { get; private set; }
    public bool CanMarkNoShow { get; private set; }
    public bool CanViewMeetingLink { get; private set; }
    public bool CanEditMeetingLink { get; private set; }
    public bool CanPatientJoinNow { get; private set; }
    public int PatientModifyCutoffHours => appointmentService.PatientModifyCutoffHours;
    public int NoShowGracePeriodMinutes => appointmentService.NoShowGracePeriodMinutes;
    public string ClinicTimeZoneId => clock.TimeZoneId;
    public FeedbackEligibility? FeedbackEligibility { get; private set; }

    [BindProperty]
    public string DeclineReason { get; set; } = string.Empty;

    [BindProperty]
    public int FeedbackRating { get; set; }

    [BindProperty]
    public string? FeedbackComment { get; set; }

    [BindProperty]
    public string? MeetingLinkInput { get; set; }

    public DateTime ToClinicTime(DateTime utcTime) =>
        clock.ToClinicTime(new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)));

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (!await CanAccessAppointmentAsync(appointment))
        {
            return Forbid();
        }

        var isStaffOrAdmin = User.IsStaffOrAdmin();
        IsDoctor = !isStaffOrAdmin && User.IsDoctor();
        Appointment = appointment;
        CanModify = isStaffOrAdmin
            ? appointmentService.CanModify(appointment, isStaffOrAdmin: true)
            : !IsDoctor && appointmentService.CanModify(appointment, isStaffOrAdmin: false);
        CanCheckIn = isStaffOrAdmin && appointmentService.CanCheckIn(appointment);
        CanStartConsultation = (isStaffOrAdmin || IsDoctor) && appointmentService.CanStartConsultation(appointment);
        CanComplete = (isStaffOrAdmin || IsDoctor) && appointmentService.CanComplete(appointment);
        CanMarkNoShow = (isStaffOrAdmin || IsDoctor) && appointmentService.CanMarkNoShow(appointment);

        int? ownDoctorId = null;
        if (IsDoctor && doctorService is not null)
        {
            var uid = User.GetUserId();
            var ownDoc = uid is null ? null : await doctorService.GetByUserIdAsync(uid);
            ownDoctorId = ownDoc?.Id;
        }

        CanViewMeetingLink = TelehealthService.CanViewMeetingLink(
            appointment,
            isStaffOrAdmin,
            User.GetUserId(),
            ownDoctorId);
        CanEditMeetingLink = appointment.IsOnline &&
            appointment.Status.IsActive() &&
            (isStaffOrAdmin || (ownDoctorId.HasValue && ownDoctorId.Value == appointment.DoctorId));
        CanPatientJoinNow = !isStaffOrAdmin && !IsDoctor && CanViewMeetingLink &&
            (telehealthService?.CanPatientJoinNow(appointment) ?? false);
        MeetingLinkInput = CanEditMeetingLink ? appointment.MeetingLink : null;

        if (feedbackService is not null && !isStaffOrAdmin && !IsDoctor)
        {
            FeedbackEligibility = await feedbackService.GetEligibilityAsync(id, User.GetUserId());
        }

        return Page();
    }

    public async Task<IActionResult> OnGetDownloadIcsAsync(int id)
    {
        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (!await CanAccessAppointmentAsync(appointment))
        {
            return Forbid();
        }

        if (appointment.Status != AppointmentStatus.Confirmed)
        {
            return BadRequest("Calendar files are only available for confirmed appointments.");
        }

        var icsContent = _icsCalendarService.BuildAppointmentIcs(appointment);
        var fileRef = string.IsNullOrWhiteSpace(appointment.BookingReference)
            ? $"appointment-{appointment.Id}"
            : appointment.BookingReference;
        return File(
            Encoding.UTF8.GetBytes(icsContent),
            "text/calendar; charset=utf-8",
            $"clinicbooking-{fileRef}.ics");
    }

    public async Task<IActionResult> OnPostConfirmAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.ConfirmAsync(id, actor: User.GetActorLabel());
        SetResultMessages(result, "Appointment confirmed.");
        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostDeclineAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.DeclineAsync(id, DeclineReason, actor: User.GetActorLabel());
        SetResultMessages(result, "Appointment request declined.");
        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostCancelAsync(int id)
    {
        if (!User.IsStaffOrAdmin() && User.IsDoctor())
        {
            return Forbid();
        }

        var appointment = await appointmentService.GetByIdAsync(id);
        if (appointment is null)
        {
            return NotFound();
        }

        if (!await CanAccessAppointmentAsync(appointment))
        {
            return Forbid();
        }

        var result = await appointmentService.CancelAsync(
            id,
            isPatientActor: !User.IsStaffOrAdmin(),
            actor: User.GetActorLabel());
        SetResultMessages(result, "Appointment cancelled.");
        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostCheckInAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.CheckInAsync(id, actor: User.GetActorLabel());
        SetResultMessages(result, "Patient checked in and added to the queue.");
        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostStartConsultationAsync(int id)
    {
        var guard = await AuthorizeOutcomeUpdateAsync(id);
        if (guard is not null)
        {
            return guard;
        }

        var result = await appointmentService.StartConsultationAsync(id, actor: User.GetActorLabel());
        SetResultMessages(result, "Consultation started.");
        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        var guard = await AuthorizeOutcomeUpdateAsync(id);
        if (guard is not null)
        {
            return guard;
        }

        var (success, error) = await appointmentService.CompleteAsync(id, actor: User.GetActorLabel());
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as completed."
            : error;

        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostMarkNoShowAsync(int id)
    {
        var guard = await AuthorizeOutcomeUpdateAsync(id);
        if (guard is not null)
        {
            return guard;
        }

        var (success, error) = await appointmentService.MarkNoShowAsync(id, actor: User.GetActorLabel());
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as No-Show."
            : error;

        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostSubmitFeedbackAsync(int id)
    {
        if (feedbackService is null || User.IsStaffOrAdmin() || User.IsDoctor())
        {
            return Forbid();
        }

        var result = await feedbackService.SubmitAsync(
            id,
            User.GetUserId(),
            FeedbackRating,
            FeedbackComment);

        if (result.Forbidden)
        {
            return Forbid();
        }

        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? "Thank you! Your visit feedback has been submitted."
            : result.Error;

        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostSaveMeetingLinkAsync(int id)
    {
        if (telehealthService is null || (!User.IsStaffOrAdmin() && !User.IsDoctor()))
        {
            return Forbid();
        }

        var result = await telehealthService.SetMeetingLinkAsync(
            id,
            MeetingLinkInput,
            User.IsStaffOrAdmin(),
            User.GetUserId(),
            User.GetActorLabel());

        if (result.Forbidden)
        {
            return Forbid();
        }

        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? "Online meeting link saved."
            : result.Error;

        return RedirectToPage("./Details", new { id });
    }

    private void SetResultMessages(AppointmentResult result, string successMessage)
    {
        if (result.Success)
        {
            TempData["StatusMessage"] = successMessage;
            if (!string.IsNullOrEmpty(result.Warning))
            {
                TempData["WarningMessage"] = result.Warning;
            }
        }
        else
        {
            TempData["ErrorMessage"] = result.Error;
        }
    }

    private async Task<IActionResult?> AuthorizeOutcomeUpdateAsync(int appointmentId)
    {
        if (User.IsStaffOrAdmin())
        {
            return null;
        }

        if (!User.IsDoctor())
        {
            return Forbid();
        }

        var appointment = await appointmentService.GetByIdAsync(appointmentId);
        if (appointment is null)
        {
            return NotFound();
        }

        var userId = User.GetUserId();
        var ownDoctor = userId is null || doctorService is null
            ? null
            : await doctorService.GetByUserIdAsync(userId);
        if (ownDoctor is null || appointment.DoctorId != ownDoctor.Id)
        {
            return Forbid();
        }

        return null;
    }

    private async Task<bool> CanAccessAppointmentAsync(Appointment appointment)
    {
        if (User.IsStaffOrAdmin())
        {
            return true;
        }

        var userId = User.GetUserId();
        if (userId is null)
        {
            return false;
        }

        if (User.IsDoctor())
        {
            var ownDoctor = doctorService is null ? null : await doctorService.GetByUserIdAsync(userId);
            return ownDoctor is not null && appointment.DoctorId == ownDoctor.Id;
        }

        return await patientService.CanAccountAccessPatientAsync(userId, appointment.PatientId);
    }
}
