using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Queue;

[Authorize(Roles = Roles.AdminStaffOrDoctor)]
public class IndexModel(
    QueueService queueService,
    AppointmentService appointmentService,
    DoctorService doctorService) : PageModel
{
    public QueueBoardData Board { get; private set; } = null!;
    public bool IsDoctorView { get; private set; }
    public Doctor? OwnDoctor { get; private set; }

    public bool CanMarkNoShow(Appointment appointment) =>
        appointmentService.CanMarkNoShow(appointment);

    public async Task<IActionResult> OnGetAsync()
    {
        var guard = await LoadBoardAsync();
        return guard ?? Page();
    }

    public async Task<IActionResult> OnGetBoardPartialAsync()
    {
        var guard = await LoadBoardAsync();
        if (guard is not null)
        {
            return guard;
        }

        return Partial("_QueueBoardContent", this);
    }

    public async Task<IActionResult> OnPostCheckInAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await appointmentService.CheckInAsync(id, actor: User.GetActorLabel());
        SetResultMessages(result, "Patient checked in and added to the queue.");
        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostStartConsultationAsync(int id)
    {
        var guard = await AuthorizeDoctorOrStaffForAppointmentAsync(id);
        if (guard is not null)
        {
            return guard;
        }

        var result = await appointmentService.StartConsultationAsync(id, actor: User.GetActorLabel());
        SetResultMessages(result, "Consultation started.");
        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        var guard = await AuthorizeDoctorOrStaffForAppointmentAsync(id);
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
        var guard = await AuthorizeDoctorOrStaffForAppointmentAsync(id);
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

    private async Task<IActionResult?> LoadBoardAsync()
    {
        var isStaffOrAdmin = User.IsStaffOrAdmin();
        IsDoctorView = !isStaffOrAdmin && User.IsDoctor();

        int? restrictToDoctorId = null;
        if (IsDoctorView)
        {
            var userId = User.GetUserId();
            OwnDoctor = userId is null ? null : await doctorService.GetByUserIdAsync(userId);
            if (OwnDoctor is null)
            {
                return Forbid();
            }

            restrictToDoctorId = OwnDoctor.Id;
        }

        Board = await queueService.GetQueueBoardAsync(restrictToDoctorId);
        return null;
    }

    private async Task<IActionResult?> AuthorizeDoctorOrStaffForAppointmentAsync(int appointmentId)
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
}
