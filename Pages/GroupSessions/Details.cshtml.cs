using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.GroupSessions;

[Authorize]
public class DetailsModel(
    GroupSessionService groupSessionService,
    PatientService patientService,
    DoctorService doctorService,
    WaitlistService waitlistService,
    ClinicClock clock,
    PackageService? packageService = null) : PageModel
{
    public GroupSessionDetails SessionDetails { get; private set; } = null!;
    public bool IsStaffOrAdmin { get; private set; }
    public bool IsDoctor { get; private set; }
    public bool CanViewRoster { get; private set; }
    public bool IsFutureSession { get; private set; }
    public List<Appointment> VisibleSeats { get; private set; } = [];
    public List<Patient> AccountPatients { get; private set; } = [];
    public List<EligiblePackageOption> EligiblePackages { get; private set; } = [];
    public SelectList? PatientOptions { get; private set; }
    public string ClinicTimeZoneId => clock.TimeZoneId;

    [BindProperty]
    public int SelectedPatientId { get; set; }

    [BindProperty]
    public int? PatientPackageId { get; set; }

    [BindProperty]
    [StringLength(500)]
    public string Reason { get; set; } = string.Empty;

    [BindProperty]
    [StringLength(ServiceBookingRuleService.MaxOverrideReasonLength)]
    public string? RuleOverrideReason { get; set; }

    [BindProperty]
    [StringLength(500)]
    public string CancellationReason { get; set; } = string.Empty;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var loaded = await LoadPageStateAsync(id);
        return loaded ? Page() : NotFound();
    }

    public async Task<IActionResult> OnPostBookSeatAsync(int id)
    {
        if (User.IsDoctor() && !User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var isStaffOrAdmin = User.IsStaffOrAdmin();
        int targetPatientId;

        if (isStaffOrAdmin)
        {
            if (SelectedPatientId <= 0)
            {
                TempData["ErrorMessage"] = "Please select a patient.";
                return RedirectToPage("./Details", new { id });
            }
            targetPatientId = SelectedPatientId;
        }
        else
        {
            var userId = User.GetUserId();
            var accountPatients = userId is null ? [] : await patientService.GetAccountPatientsAsync(userId);
            if (accountPatients.Count == 0)
            {
                return Forbid();
            }

            var resolved = SelectedPatientId <= 0
                ? accountPatients[0]
                : accountPatients.FirstOrDefault(p => p.Id == SelectedPatientId);
            if (resolved is null)
            {
                return Forbid();
            }
            targetPatientId = resolved.Id;
        }

        var result = await groupSessionService.BookSeatAsync(
            sessionId: id,
            patientId: targetPatientId,
            reason: Reason,
            isPatientActor: !isStaffOrAdmin,
            actor: User.GetActorLabel(),
            ruleOverrideReason: isStaffOrAdmin ? RuleOverrideReason : null,
            patientPackageId: !isStaffOrAdmin ? PatientPackageId : null);

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.Error ?? "Could not book seat.";
            return RedirectToPage("./Details", new { id });
        }

        TempData["StatusMessage"] = result.ResultingStatus == AppointmentStatus.Confirmed
            ? $"Seat confirmed (Reference: {result.BookingReference})."
            : $"Seat request submitted (Reference: {result.BookingReference}). Awaiting clinic confirmation.";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }

        return RedirectToPage("./Details", new { id });
    }

    public async Task<IActionResult> OnPostJoinWaitlistAsync(int id)
    {
        if (User.IsStaffOrAdmin() || User.IsDoctor())
        {
            return Forbid();
        }

        var userId = User.GetUserId();
        var accountPatients = userId is null ? [] : await patientService.GetAccountPatientsAsync(userId);
        if (accountPatients.Count == 0)
        {
            return Forbid();
        }

        var resolved = SelectedPatientId <= 0
            ? accountPatients[0]
            : accountPatients.FirstOrDefault(p => p.Id == SelectedPatientId);
        if (resolved is null)
        {
            return Forbid();
        }

        var result = await waitlistService.JoinGroupSessionWaitlistAsync(resolved.Id, id, Reason);
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.Error ?? "Could not join waitlist.";
            return RedirectToPage("./Details", new { id });
        }

        TempData["StatusMessage"] = "Joined the waitlist for this group session. You will be notified if a seat opens.";
        return RedirectToPage("/Waitlist/Index");
    }

    public async Task<IActionResult> OnPostCancelSessionAsync(int id)
    {
        if (!User.IsStaffOrAdmin())
        {
            return Forbid();
        }

        var result = await groupSessionService.CancelSessionAsync(
            id,
            CancellationReason,
            actor: User.GetActorLabel());

        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? $"Group session cancelled ({result.CancelledSeatCount} {(result.CancelledSeatCount == 1 ? "seat" : "seats")} cancelled and notified)."
            : result.Error;

        return RedirectToPage("./Details", new { id });
    }

    private async Task<bool> LoadPageStateAsync(int id)
    {
        var details = await groupSessionService.GetSessionDetailsAsync(id);
        if (details is null)
        {
            return false;
        }

        SessionDetails = details;
        IsStaffOrAdmin = User.IsStaffOrAdmin();
        IsDoctor = !IsStaffOrAdmin && User.IsDoctor();
        IsFutureSession = details.Summary.StartTime > clock.Now;

        if (IsStaffOrAdmin)
        {
            CanViewRoster = true;
            VisibleSeats = details.Seats.ToList();

            var allPatients = await patientService.GetAllAsync();
            PatientOptions = new SelectList(
                allPatients.Select(p => new
                {
                    p.Id,
                    Label = p.IsDependent
                        ? $"{p.FirstName} {p.LastName} ({p.Relationship ?? "Dependent"} — {p.GuardianUser?.Email ?? p.Email})"
                        : $"{p.FirstName} {p.LastName} ({p.Email})"
                }),
                "Id",
                "Label",
                SelectedPatientId);
        }
        else if (IsDoctor)
        {
            var userId = User.GetUserId();
            var ownDoctor = userId is null ? null : await doctorService.GetByUserIdAsync(userId);
            CanViewRoster = ownDoctor is not null && ownDoctor.Id == details.Summary.DoctorId;
            VisibleSeats = CanViewRoster ? details.Seats.ToList() : [];
        }
        else
        {
            var userId = User.GetUserId();
            AccountPatients = userId is null ? [] : await patientService.GetAccountPatientsAsync(userId);
            var allowedIds = AccountPatients.Select(p => p.Id).ToHashSet();
            VisibleSeats = details.Seats.Where(s => allowedIds.Contains(s.PatientId)).ToList();

            if (AccountPatients.Count > 0)
            {
                if (SelectedPatientId <= 0)
                {
                    SelectedPatientId = AccountPatients[0].Id;
                }

                if (packageService is not null)
                {
                    EligiblePackages = await packageService.GetEligibleForBookingAsync(
                        SelectedPatientId,
                        details.Summary.ClinicServiceId);
                }

                PatientOptions = new SelectList(
                    AccountPatients.Select(p => new
                    {
                        p.Id,
                        Label = p.IsDependent
                            ? $"{p.FirstName} {p.LastName} ({p.Relationship ?? "Dependent"})"
                            : $"{p.FirstName} {p.LastName} (Myself)"
                    }),
                    "Id",
                    "Label",
                    SelectedPatientId);
            }
        }

        return true;
    }
}
