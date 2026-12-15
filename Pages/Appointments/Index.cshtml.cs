using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Appointments;

public class IndexModel(
    AppointmentService appointmentService,
    DoctorService doctorService,
    PatientService patientService) : PageModel
{
    public List<Appointment> Appointments { get; private set; } = [];
    public SelectList DoctorOptions { get; private set; } = null!;
    public bool IsDoctor { get; private set; }

    [BindProperty(SupportsGet = true)]
    public DateOnly? Date { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? DoctorId { get; set; }

    [BindProperty(SupportsGet = true)]
    public AppointmentStatus? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Reference { get; set; }

    public bool HasFilters =>
        Date.HasValue ||
        (!IsDoctor && DoctorId.HasValue) ||
        Status.HasValue ||
        !string.IsNullOrWhiteSpace(Reference);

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

    public async Task<IActionResult> OnGetAsync()
    {
        var isStaffOrAdmin = User.IsStaffOrAdmin();
        IsDoctor = !isStaffOrAdmin && User.IsDoctor();

        IReadOnlyCollection<int>? scopedPatientIds = null;
        int? effectiveDoctorId = DoctorId;

        if (IsDoctor)
        {
            var ownDoctor = await GetOwnDoctorAsync();
            if (ownDoctor is null)
            {
                return Forbid();
            }

            // Never trust a DoctorId query parameter for Doctor accounts.
            effectiveDoctorId = ownDoctor.Id;
            DoctorId = ownDoctor.Id;
            DoctorOptions = new SelectList(new[] { ownDoctor }, nameof(Doctor.Id), nameof(Doctor.FullName), ownDoctor.Id);
        }
        else
        {
            if (!isStaffOrAdmin)
            {
                var accountPatientIds = await GetAccountPatientIdsAsync();
                if (accountPatientIds.Count == 0)
                {
                    return Forbid();
                }

                scopedPatientIds = accountPatientIds;
            }

            var doctors = await doctorService.GetAllAsync();
            DoctorOptions = new SelectList(doctors, nameof(Doctor.Id), nameof(Doctor.FullName), DoctorId);
        }

        Appointments = await appointmentService.GetAllAsync(Date, effectiveDoctorId, Status, patientId: null, Reference, patientIds: scopedPatientIds);
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.ConfirmAsync(id, actor: User.GetActorLabel());
        SetResultMessages(result, "Appointment confirmed.");
        return RedirectToPage("./Index", RouteValues());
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

            var accountPatientIds = await GetAccountPatientIdsAsync();
            if (accountPatientIds.Count == 0 || !accountPatientIds.Contains(appointment.PatientId))
            {
                return Forbid();
            }
        }

        var result = await appointmentService.CancelAsync(
            id,
            isPatientActor: !isStaffOrAdmin,
            actor: User.GetActorLabel());
        SetResultMessages(result, "Appointment cancelled.");
        return RedirectToPage("./Index", RouteValues());
    }

    public async Task<IActionResult> OnPostCheckInAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.CheckInAsync(id, actor: User.GetActorLabel());
        SetResultMessages(result, "Patient checked in and added to the queue.");
        return RedirectToPage("./Index", RouteValues());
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
        return RedirectToPage("./Index", RouteValues());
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

        return RedirectToPage("./Index", RouteValues());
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

        return RedirectToPage("./Index", RouteValues());
    }

    private object RouteValues() =>
        new
        {
            Date = Date?.ToString("yyyy-MM-dd"),
            DoctorId = User.IsDoctor() && !User.IsStaffOrAdmin() ? null : DoctorId,
            Status,
            Reference
        };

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

        var ownDoctor = await GetOwnDoctorAsync();
        if (ownDoctor is null || appointment.DoctorId != ownDoctor.Id)
        {
            return Forbid();
        }

        return null;
    }

    private async Task<List<int>> GetAccountPatientIdsAsync()
    {
        var userId = User.GetUserId();
        return userId is null ? [] : await patientService.GetAccountPatientIdsAsync(userId);
    }

    private async Task<Doctor?> GetOwnDoctorAsync()
    {
        var userId = User.GetUserId();
        return userId is null ? null : await doctorService.GetByUserIdAsync(userId);
    }
}
