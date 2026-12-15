using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record MeetingLinkValidationResult(
    bool IsValid,
    string? NormalizedLink = null,
    string? Error = null);

public record MeetingLinkUpdateResult(
    bool Success,
    bool Forbidden = false,
    string? Error = null);

public class TelehealthService(
    AppDbContext db,
    ClinicClock clock,
    ILogger<TelehealthService> logger)
{
    public const int MaxMeetingLinkLength = 500;
    public const int JoinWindowLeadMinutes = 15;
    public const string MissingLinkMessage = "The doctor will add the link soon";

    public static MeetingLinkValidationResult ValidateMeetingLink(string? rawLink, bool allowEmpty = true)
    {
        var trimmed = rawLink?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return allowEmpty
                ? new MeetingLinkValidationResult(true, null)
                : new MeetingLinkValidationResult(false, Error: "Please enter an https meeting link.");
        }

        if (trimmed.Length > MaxMeetingLinkLength)
        {
            return new MeetingLinkValidationResult(
                false,
                Error: $"Meeting link cannot exceed {MaxMeetingLinkLength} characters.");
        }

        if (trimmed.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return new MeetingLinkValidationResult(
                false,
                Error: "Meeting link must be a valid https URL without spaces.");
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return new MeetingLinkValidationResult(
                false,
                Error: "Meeting link must be a valid https:// URL.");
        }

        return new MeetingLinkValidationResult(true, trimmed);
    }

    public static bool CanViewMeetingLink(
        Appointment appointment,
        bool isStaffOrAdmin,
        string? userId,
        int? ownDoctorId)
    {
        if (!appointment.IsOnline)
        {
            return false;
        }

        if (isStaffOrAdmin)
        {
            return true;
        }

        if (ownDoctorId.HasValue && appointment.DoctorId == ownDoctorId.Value)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(userId) && appointment.Patient is not null)
        {
            return string.Equals(appointment.Patient.UserId, userId, StringComparison.Ordinal) ||
                   string.Equals(appointment.Patient.GuardianUserId, userId, StringComparison.Ordinal);
        }

        return false;
    }

    public bool CanPatientJoinNow(Appointment appointment, DateTime? now = null)
    {
        if (!appointment.IsOnline ||
            appointment.Status != AppointmentStatus.Confirmed ||
            string.IsNullOrWhiteSpace(appointment.MeetingLink))
        {
            return false;
        }

        var referenceNow = now ?? clock.Now;
        var joinOpen = appointment.StartTime.AddMinutes(-JoinWindowLeadMinutes);
        return referenceNow >= joinOpen && referenceNow <= appointment.EndTime;
    }

    public async Task<MeetingLinkUpdateResult> SetMeetingLinkAsync(
        int appointmentId,
        string? rawLink,
        bool isStaffOrAdmin,
        string? userId,
        string? actor)
    {
        var appointment = await db.Appointments
            .Include(a => a.Doctor)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment is null)
        {
            return new MeetingLinkUpdateResult(false, Error: "Appointment not found.");
        }

        var isAssignedDoctor = !isStaffOrAdmin &&
            !string.IsNullOrWhiteSpace(userId) &&
            appointment.Doctor is not null &&
            string.Equals(appointment.Doctor.UserId, userId, StringComparison.Ordinal);

        if (!isStaffOrAdmin && !isAssignedDoctor)
        {
            return new MeetingLinkUpdateResult(
                false,
                Forbidden: true,
                Error: "Only the assigned doctor or clinic staff can manage the meeting link.");
        }

        if (!appointment.IsOnline)
        {
            return new MeetingLinkUpdateResult(
                false,
                Error: "Meeting links can only be added to online appointments.");
        }

        if (!appointment.Status.IsActive())
        {
            return new MeetingLinkUpdateResult(
                false,
                Error: "Meeting links can only be updated on pending or confirmed appointments.");
        }

        var validation = ValidateMeetingLink(rawLink, allowEmpty: true);
        if (!validation.IsValid)
        {
            return new MeetingLinkUpdateResult(false, Error: validation.Error);
        }

        var hadLink = !string.IsNullOrWhiteSpace(appointment.MeetingLink);
        var hasNewLink = !string.IsNullOrWhiteSpace(validation.NormalizedLink);
        appointment.MeetingLink = validation.NormalizedLink;

        if (!hasNewLink)
        {
            appointment.MissingLinkReminderSentAtUtc = null;
        }

        var normalizedActor = string.IsNullOrWhiteSpace(actor)
            ? (isStaffOrAdmin ? Roles.Staff : Roles.Doctor)
            : actor.Trim();

        // Never store or log the raw meeting link URL in logs or audit notes.
        var historyNote = hasNewLink
            ? (hadLink ? "Online meeting link updated." : "Online meeting link added.")
            : "Online meeting link cleared.";

        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = appointment.Id,
            FromStatus = appointment.Status,
            ToStatus = appointment.Status,
            Action = "Meeting Link Updated",
            ChangedBy = normalizedActor,
            Notes = historyNote,
            ChangedAtUtc = clock.UtcNow
        });

        await db.SaveChangesAsync();

        // Never log the meeting link itself.
        logger.LogInformation(
            "Updated telehealth meeting link status (HasLink={HasLink}) for AppointmentId={AppointmentId}.",
            hasNewLink,
            appointment.Id);

        return new MeetingLinkUpdateResult(true);
    }
}
