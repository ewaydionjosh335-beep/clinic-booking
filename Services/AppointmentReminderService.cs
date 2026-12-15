using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Services;

public record ReminderRunResult(int DueCount, int SentCount, int FailedCount);

public class AppointmentReminderService(
    AppDbContext db,
    IEmailService emailService,
    ClinicClock clock,
    ILogger<AppointmentReminderService> logger,
    IOptions<ClinicOptions>? options = null,
    NotificationService? notificationService = null)
{
    private readonly ClinicOptions _options = options?.Value ?? new ClinicOptions();
    private readonly NotificationService _notificationService =
        notificationService ?? new NotificationService(
            emailService,
            NullLogger<NotificationService>.Instance,
            new NotificationPreferenceService(db, clock));

    public int ReminderLeadHours => Math.Max(1, _options.ReminderLeadHours);

    public async Task<ReminderRunResult> ProcessDueRemindersAsync(CancellationToken cancellationToken = default)
    {
        var nowClinic = clock.Now;
        var windowEnd = nowClinic.AddHours(ReminderLeadHours);

        var dueIds = await db.Appointments
            .AsNoTracking()
            .Where(a =>
                a.Status == AppointmentStatus.Confirmed &&
                a.ReminderSentAtUtc == null &&
                a.StartTime > nowClinic &&
                a.StartTime <= windowEnd)
            .OrderBy(a => a.StartTime)
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);

        var sentCount = 0;
        var failedCount = 0;

        foreach (var appointmentId in dueIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var appointment = await db.Appointments
                    .Include(a => a.Patient)
                        .ThenInclude(p => p!.User)
                    .Include(a => a.Patient)
                        .ThenInclude(p => p!.GuardianUser)
                    .Include(a => a.Doctor)
                    .Include(a => a.ClinicService)
                    .FirstOrDefaultAsync(a => a.Id == appointmentId, cancellationToken);

                var currentClinicNow = clock.Now;
                var currentWindowEnd = currentClinicNow.AddHours(ReminderLeadHours);

                if (appointment is null ||
                    appointment.Patient is null ||
                    appointment.Doctor is null ||
                    appointment.Status != AppointmentStatus.Confirmed ||
                    appointment.ReminderSentAtUtc.HasValue ||
                    appointment.StartTime <= currentClinicNow ||
                    appointment.StartTime > currentWindowEnd)
                {
                    continue;
                }

                var recipientEmail = PatientService.ResolveNotificationEmail(appointment.Patient);
                var patientName = $"{appointment.Patient.FirstName} {appointment.Patient.LastName}";
                var refSuffix = string.IsNullOrWhiteSpace(appointment.BookingReference)
                    ? string.Empty
                    : $" ({appointment.BookingReference})";
                var subject = $"ClinicBooking: Appointment Reminder{refSuffix}";
                var serviceLine = appointment.ClinicService is not null
                    ? $"Service: {appointment.ClinicService.Name} ({appointment.ClinicService.DurationMinutes} min)\n"
                    : string.Empty;
                var telehealthLine = appointment.IsOnline
                    ? !string.IsNullOrWhiteSpace(appointment.MeetingLink)
                        ? $"Visit Mode: Online\nMeeting Link: {appointment.MeetingLink}\n"
                        : $"Visit Mode: Online\nMeeting Link: {TelehealthService.MissingLinkMessage}.\n"
                    : string.Empty;

                var body = $"""
                    Hello {patientName},

                    This is a friendly reminder of your upcoming confirmed clinic appointment.

                    Patient: {patientName}
                    Reference: {appointment.BookingReference}
                    Doctor: {appointment.Doctor.FullName} ({appointment.Doctor.Specialization})
                    {serviceLine}{telehealthLine}Date & Time: {appointment.StartTime:yyyy-MM-dd HH:mm} - {appointment.EndTime:HH:mm} ({clock.TimeZoneId})
                    Reason: {appointment.Reason}
                    Status: {appointment.Status.ToDisplayName()}

                    If you need to reschedule or cancel, please sign in to ClinicBooking or contact the clinic.

                    Thank you,
                    ClinicBooking
                    """;

                var recipientUserId = PatientService.ResolveNotificationUserId(appointment.Patient);
                var sendResult = await _notificationService.SendEmailAsync(
                    NotificationEventType.AppointmentReminder,
                    recipientUserId,
                    recipientEmail,
                    patientName,
                    subject,
                    body,
                    cancellationToken);

                if (sendResult.Sent)
                {
                    appointment.ReminderSentAtUtc = clock.UtcNow;
                    await db.SaveChangesAsync(cancellationToken);
                    sentCount++;

                    logger.LogInformation(
                        "Sent appointment reminder for AppointmentId={AppointmentId} ({Reference}) to {Email}",
                        appointment.Id,
                        appointment.BookingReference,
                        recipientEmail);
                }
                else if (sendResult.SkippedByPreference)
                {
                    appointment.ReminderSentAtUtc = clock.UtcNow;
                    await db.SaveChangesAsync(cancellationToken);

                    logger.LogDebug(
                        "Skipped appointment reminder for AppointmentId={AppointmentId} ({Reference}) due to user preference.",
                        appointment.Id,
                        appointment.BookingReference);
                }
                else
                {
                    failedCount++;
                    logger.LogWarning(
                        "Failed to send reminder for AppointmentId={AppointmentId}: {Error}; will retry on a later check.",
                        appointmentId,
                        sendResult.Error);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failedCount++;
                logger.LogWarning(
                    ex,
                    "Failed to send reminder for AppointmentId={AppointmentId}; will retry on a later check.",
                    appointmentId);
            }
        }

        // Notify doctors 24 hours before any confirmed online appointment still missing a meeting link.
        await ProcessMissingOnlineLinkRemindersAsync(cancellationToken);

        return new ReminderRunResult(dueIds.Count, sentCount, failedCount);
    }

    public async Task<ReminderRunResult> ProcessMissingOnlineLinkRemindersAsync(CancellationToken cancellationToken = default)
    {
        var nowClinic = clock.Now;
        var windowEnd = nowClinic.AddHours(ReminderLeadHours);

        var dueIds = await db.Appointments
            .AsNoTracking()
            .Where(a =>
                a.IsOnline &&
                a.Status == AppointmentStatus.Confirmed &&
                (a.MeetingLink == null || a.MeetingLink == "") &&
                a.MissingLinkReminderSentAtUtc == null &&
                a.StartTime > nowClinic &&
                a.StartTime <= windowEnd)
            .OrderBy(a => a.StartTime)
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);

        if (dueIds.Count == 0)
        {
            return new ReminderRunResult(0, 0, 0);
        }

        var sentCount = 0;
        var failedCount = 0;

        foreach (var appointmentId in dueIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var appointment = await db.Appointments
                .Include(a => a.Doctor)
                .Include(a => a.Patient)
                .Include(a => a.ClinicService)
                .FirstOrDefaultAsync(a => a.Id == appointmentId, cancellationToken);

            var currentNow = clock.Now;
            var currentEnd = currentNow.AddHours(ReminderLeadHours);

            if (appointment is null ||
                appointment.Doctor is null ||
                !appointment.IsOnline ||
                appointment.Status != AppointmentStatus.Confirmed ||
                !string.IsNullOrWhiteSpace(appointment.MeetingLink) ||
                appointment.MissingLinkReminderSentAtUtc.HasValue ||
                appointment.StartTime <= currentNow ||
                appointment.StartTime > currentEnd)
            {
                continue;
            }

            var refSuffix = string.IsNullOrWhiteSpace(appointment.BookingReference)
                ? string.Empty
                : $" ({appointment.BookingReference})";
            var patientLabel = appointment.Patient is null
                ? $"Patient #{appointment.PatientId}"
                : $"{appointment.Patient.FirstName} {appointment.Patient.LastName}";
            var serviceLabel = appointment.ClinicService?.Name ?? "Online Consultation";
            var subject = $"ClinicBooking: Add Online Meeting Link{refSuffix}";
            var body = $"""
                Hello {appointment.Doctor.FullName},

                You have an upcoming confirmed online visit within the next {ReminderLeadHours} hours that does not have a meeting link yet.

                Reference: {appointment.BookingReference}
                Patient: {patientLabel}
                Service: {serviceLabel}
                Date & Time: {appointment.StartTime:yyyy-MM-dd HH:mm} - {appointment.EndTime:HH:mm} ({clock.TimeZoneId})

                Please sign in to ClinicBooking and add an https meeting link on the appointment details page.

                Thank you,
                ClinicBooking
                """;

            var sendResult = await _notificationService.SendEmailAsync(
                NotificationEventType.OnlineVisitLinkReminder,
                appointment.Doctor.UserId,
                appointment.Doctor.Email,
                appointment.Doctor.FullName,
                subject,
                body,
                cancellationToken);

            if (sendResult.Sent || sendResult.SkippedByPreference)
            {
                appointment.MissingLinkReminderSentAtUtc = clock.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                if (sendResult.Sent)
                {
                    sentCount++;
                }
            }
            else
            {
                failedCount++;
            }
        }

        return new ReminderRunResult(dueIds.Count, sentCount, failedCount);
    }
}
