using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Services;

public record ReminderRunResult(int DueCount, int SentCount, int FailedCount);

public class AppointmentReminderService(
    AppDbContext db,
    IEmailService emailService,
    ClinicClock clock,
    ILogger<AppointmentReminderService> logger,
    IOptions<ClinicOptions>? options = null)
{
    private readonly ClinicOptions _options = options?.Value ?? new ClinicOptions();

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

        if (dueIds.Count == 0)
        {
            return new ReminderRunResult(0, 0, 0);
        }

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

                var body = $"""
                    Hello {patientName},

                    This is a friendly reminder of your upcoming confirmed clinic appointment.

                    Patient: {patientName}
                    Reference: {appointment.BookingReference}
                    Doctor: {appointment.Doctor.FullName} ({appointment.Doctor.Specialization})
                    {serviceLine}Date & Time: {appointment.StartTime:yyyy-MM-dd HH:mm} - {appointment.EndTime:HH:mm} ({clock.TimeZoneId})
                    Reason: {appointment.Reason}
                    Status: {appointment.Status.ToDisplayName()}

                    If you need to reschedule or cancel, please sign in to ClinicBooking or contact the clinic.

                    Thank you,
                    ClinicBooking
                    """;

                await emailService.SendAsync(
                    recipientEmail,
                    patientName,
                    subject,
                    body,
                    cancellationToken);

                appointment.ReminderSentAtUtc = clock.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                sentCount++;

                logger.LogInformation(
                    "Sent appointment reminder for AppointmentId={AppointmentId} ({Reference}) to {Email}",
                    appointment.Id,
                    appointment.BookingReference,
                    recipientEmail);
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

        return new ReminderRunResult(dueIds.Count, sentCount, failedCount);
    }
}
