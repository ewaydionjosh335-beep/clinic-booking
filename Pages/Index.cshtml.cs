using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages;

public class IndexModel(
    AppointmentService appointmentService,
    PatientService patientService,
    DoctorService doctorService,
    StaffService staffService,
    ClinicClock clock,
    FeedbackService? feedbackService = null,
    TelehealthService? telehealthService = null) : PageModel
{
    public DateOnly Today { get; private set; }
    public bool IsAdmin { get; private set; }
    public bool IsStaffOrAdmin { get; private set; }
    public bool IsDoctor { get; private set; }

    // Admin / Staff dashboard data
    public List<Appointment> TodaysAppointments { get; private set; } = [];
    public List<Appointment> PendingAppointments { get; private set; } = [];
    public int PatientCount { get; private set; }
    public int ActiveDoctorCount { get; private set; }
    public int ActiveStaffCount { get; private set; }

    // Doctor dashboard data
    public Doctor? OwnDoctor { get; private set; }
    public List<Appointment> DoctorTodaysAppointments { get; private set; } = [];
    public List<Appointment> DoctorUpcomingAppointments { get; private set; } = [];
    public DoctorRatingSummary DoctorRatingSummary { get; private set; } = DoctorRatingSummary.Empty;
    public List<DoctorDashboardFeedbackItem> DoctorFeedbackItems { get; private set; } = [];

    // Patient dashboard data
    public Patient? OwnPatient { get; private set; }
    public List<Patient> Dependents { get; private set; } = [];
    public List<Appointment> UpcomingAppointments { get; private set; } = [];
    public List<Appointment> HistoryAppointments { get; private set; } = [];
    public HashSet<int> FeedbackEligibleAppointmentIds { get; private set; } = [];

    public DateTime ToClinicTime(DateTime utcTime) =>
        clock.ToClinicTime(new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)));

    public bool CanModify(Appointment appointment) =>
        !IsDoctor && appointmentService.CanModify(appointment, User.IsStaffOrAdmin());

    public bool CanCheckIn(Appointment appointment) =>
        User.IsStaffOrAdmin() && appointmentService.CanCheckIn(appointment);

    public bool CanStartConsultation(Appointment appointment) =>
        (User.IsStaffOrAdmin() || IsDoctor) && appointmentService.CanStartConsultation(appointment);

    public bool CanComplete(Appointment appointment) =>
        (User.IsStaffOrAdmin() || IsDoctor) && appointmentService.CanComplete(appointment);

    public bool CanMarkNoShow(Appointment appointment) =>
        (User.IsStaffOrAdmin() || IsDoctor) && appointmentService.CanMarkNoShow(appointment);

    public bool CanJoinOnline(Appointment appointment) =>
        telehealthService?.CanPatientJoinNow(appointment) ?? false;

    public async Task OnGetAsync()
    {
        Today = clock.Today;
        IsAdmin = User.IsInRole(Roles.Admin);
        IsStaffOrAdmin = User.IsStaffOrAdmin();
        IsDoctor = !IsStaffOrAdmin && User.IsDoctor();

        if (IsStaffOrAdmin)
        {
            TodaysAppointments = await appointmentService.GetAllAsync(date: Today);
            PendingAppointments = await appointmentService.GetPendingAsync();
            PatientCount = (await patientService.GetAllAsync()).Count;
            ActiveDoctorCount = (await doctorService.GetActiveAsync()).Count;
            if (IsAdmin)
            {
                ActiveStaffCount = await staffService.GetActiveCountAsync();
            }
            return;
        }

        if (IsDoctor)
        {
            var doctorUserId = User.GetUserId();
            OwnDoctor = doctorUserId is null ? null : await doctorService.GetByUserIdAsync(doctorUserId);
            if (OwnDoctor is null)
            {
                return;
            }

            DoctorTodaysAppointments = await appointmentService.GetAllAsync(date: Today, doctorId: OwnDoctor.Id);
            var allOwnDoctor = await appointmentService.GetAllAsync(doctorId: OwnDoctor.Id);
            DoctorUpcomingAppointments = allOwnDoctor
                .Where(a => DateOnly.FromDateTime(a.StartTime) > Today && a.Status.IsActive())
                .OrderBy(a => a.StartTime)
                .ToList();
            if (feedbackService is not null)
            {
                DoctorRatingSummary = await feedbackService.GetDoctorRatingSummaryAsync(OwnDoctor.Id);
                DoctorFeedbackItems = await feedbackService.GetDoctorDashboardFeedbackAsync(OwnDoctor.Id);
            }
            return;
        }

        var userId = User.GetUserId();
        var accountPatients = userId is null ? [] : await patientService.GetAccountPatientsAsync(userId);
        OwnPatient = accountPatients.FirstOrDefault(p => p.UserId == userId);
        Dependents = accountPatients.Where(p => p.GuardianUserId == userId).ToList();
        if (OwnPatient is null)
        {
            return;
        }

        var allOwn = await appointmentService.GetAllAsync(patientIds: accountPatients.Select(p => p.Id).ToList());
        var now = clock.Now;
        UpcomingAppointments = allOwn
            .Where(a => a.Status.IsActive() && a.StartTime > now)
            .OrderBy(a => a.StartTime)
            .ToList();
        HistoryAppointments = allOwn
            .Where(a => !a.Status.IsActive() || a.StartTime <= now)
            .OrderByDescending(a => a.StartTime)
            .ToList();
        if (feedbackService is not null && HistoryAppointments.Count > 0)
        {
            FeedbackEligibleAppointmentIds = await feedbackService.GetEligibleAppointmentIdsAsync(
                HistoryAppointments.Select(a => a.Id).ToList(),
                userId);
        }
    }

    public async Task<IActionResult> OnPostConfirmAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.ConfirmAsync(id, actor: User.GetActorLabel());
        if (result.Success)
        {
            TempData["StatusMessage"] = "Appointment confirmed.";
            if (!string.IsNullOrEmpty(result.Warning))
            {
                TempData["WarningMessage"] = result.Warning;
            }
        }
        else
        {
            TempData["ErrorMessage"] = result.Error;
        }

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostCheckInAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.CheckInAsync(id, actor: User.GetActorLabel());
        if (result.Success)
        {
            TempData["StatusMessage"] = "Patient checked in and added to the queue.";
            if (!string.IsNullOrEmpty(result.Warning))
            {
                TempData["WarningMessage"] = result.Warning;
            }
        }
        else
        {
            TempData["ErrorMessage"] = result.Error;
        }

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostStartConsultationAsync(int id)
    {
        var guard = await AuthorizeOutcomeUpdateAsync(id);
        if (guard is not null)
        {
            return guard;
        }

        var result = await appointmentService.StartConsultationAsync(id, actor: User.GetActorLabel());
        if (result.Success)
        {
            TempData["StatusMessage"] = "Consultation started.";
            if (!string.IsNullOrEmpty(result.Warning))
            {
                TempData["WarningMessage"] = result.Warning;
            }
        }
        else
        {
            TempData["ErrorMessage"] = result.Error;
        }

        return RedirectToPage("./Index");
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

        return RedirectToPage("./Index");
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

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostCancelAsync(int id)
    {
        var isStaffOrAdmin = User.IsStaffOrAdmin();
        if (!isStaffOrAdmin)
        {
            if (User.IsDoctor())
            {
                return Forbid();
            }

            var appointment = await appointmentService.GetByIdAsync(id);
            if (appointment is null)
            {
                return NotFound();
            }

            var userId = User.GetUserId();
            if (userId is null || !await patientService.CanAccountAccessPatientAsync(userId, appointment.PatientId))
            {
                return Forbid();
            }
        }

        var result = await appointmentService.CancelAsync(
            id,
            isPatientActor: !isStaffOrAdmin,
            actor: User.GetActorLabel());
        if (result.Success)
        {
            TempData["StatusMessage"] = "Appointment cancelled.";
            if (!string.IsNullOrEmpty(result.Warning))
            {
                TempData["WarningMessage"] = result.Warning;
            }
        }
        else
        {
            TempData["ErrorMessage"] = result.Error;
        }

        return RedirectToPage("./Index");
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
        var ownDoctor = userId is null ? null : await doctorService.GetByUserIdAsync(userId);
        if (ownDoctor is null || appointment.DoctorId != ownDoctor.Id)
        {
            return Forbid();
        }

        return null;
    }
}
