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

    [BindProperty(SupportsGet = true)]
    public DateOnly? Date { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? DoctorId { get; set; }

    [BindProperty(SupportsGet = true)]
    public AppointmentStatus? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Reference { get; set; }

    public bool HasFilters => Date.HasValue || DoctorId.HasValue || Status.HasValue || !string.IsNullOrWhiteSpace(Reference);

    public bool CanModify(Appointment appointment) =>
        appointmentService.CanModify(appointment, User.IsStaffOrAdmin());

    public async Task<IActionResult> OnGetAsync()
    {
        int? scopedPatientId = null;
        if (!User.IsStaffOrAdmin())
        {
            var ownPatient = await GetOwnPatientAsync();
            if (ownPatient is null)
            {
                return Forbid();
            }

            scopedPatientId = ownPatient.Id;
        }

        var doctors = await doctorService.GetAllAsync();
        DoctorOptions = new SelectList(doctors, nameof(Doctor.Id), nameof(Doctor.FullName), DoctorId);
        Appointments = await appointmentService.GetAllAsync(Date, DoctorId, Status, scopedPatientId, Reference);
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
            var appointment = await appointmentService.GetByIdAsync(id);
            if (appointment is null)
            {
                return NotFound();
            }

            var ownPatient = await GetOwnPatientAsync();
            if (ownPatient is null || appointment.PatientId != ownPatient.Id)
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

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var (success, error) = await appointmentService.CompleteAsync(id, actor: User.GetActorLabel());
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as completed."
            : error;

        return RedirectToPage("./Index", RouteValues());
    }

    public async Task<IActionResult> OnPostMarkNoShowAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var (success, error) = await appointmentService.MarkNoShowAsync(id, actor: User.GetActorLabel());
        TempData[success ? "StatusMessage" : "ErrorMessage"] = success
            ? "Appointment marked as No-Show."
            : error;

        return RedirectToPage("./Index", RouteValues());
    }

    private object RouteValues() =>
        new { Date = Date?.ToString("yyyy-MM-dd"), DoctorId, Status, Reference };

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

    private async Task<Patient?> GetOwnPatientAsync()
    {
        var userId = User.GetUserId();
        return userId is null ? null : await patientService.GetByUserIdAsync(userId);
    }
}
