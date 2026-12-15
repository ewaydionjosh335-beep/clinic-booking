using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record WaitlistResult(bool Success, string? Error = null, int? EntryId = null);

public record WaitlistNotifyResult(int MatchedCount, int NotifiedCount, int FailedCount);

public class WaitlistService(
    AppDbContext db,
    AvailabilityService availability,
    ScheduleService scheduleService,
    IEmailService emailService,
    ClinicClock clock,
    ILogger<WaitlistService> logger)
{
    public async Task<bool> CanJoinWaitlistAsync(
        int doctorId,
        int serviceId,
        DateOnly preferredDate,
        int? patientId = null)
    {
        var today = clock.Today;
        if (preferredDate < today || preferredDate > today.AddDays(availability.BookingWindowDays))
        {
            return false;
        }

        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == doctorId);
        if (doctor is null || !doctor.IsActive)
        {
            return false;
        }

        var service = await db.ClinicServices.AsNoTracking().FirstOrDefaultAsync(s => s.Id == serviceId);
        if (service is null || !service.IsActive)
        {
            return false;
        }

        var plan = await scheduleService.GetDayAvailabilityPlanAsync(doctorId, preferredDate);
        if (!plan.IsAvailable || plan.WorkingWindows.Count == 0)
        {
            return false;
        }

        var slots = await availability.GetBookableSlotsAsync(
            doctorId,
            preferredDate,
            service.DurationMinutes,
            patientId: patientId,
            enforceBookingWindow: true);

        return !slots.IsAvailable && slots.Slots.Count == 0;
    }

    public async Task<WaitlistResult> JoinAsync(
        int patientId,
        int doctorId,
        int serviceId,
        DateOnly preferredDate,
        string reason)
    {
        await ExpirePastEntriesAsync();

        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            return new WaitlistResult(false, "Please provide a reason for your visit before joining the waitlist.");
        }

        if (trimmedReason.Length > 500)
        {
            return new WaitlistResult(false, "Reason cannot exceed 500 characters.");
        }

        var today = clock.Today;
        if (preferredDate < today)
        {
            return new WaitlistResult(false, "You can only join the waitlist for today or a future date.");
        }

        var maxDate = today.AddDays(availability.BookingWindowDays);
        if (preferredDate > maxDate)
        {
            return new WaitlistResult(false, $"Waitlist requests are limited to {availability.BookingWindowDays} days in advance (through {maxDate:yyyy-MM-dd}).");
        }

        var patientExists = await db.Patients.AsNoTracking().AnyAsync(p => p.Id == patientId);
        if (!patientExists)
        {
            return new WaitlistResult(false, "Selected patient was not found.");
        }

        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == doctorId);
        if (doctor is null || !doctor.IsActive)
        {
            return new WaitlistResult(false, "Selected doctor is not available.");
        }

        var service = await db.ClinicServices.AsNoTracking().FirstOrDefaultAsync(s => s.Id == serviceId);
        if (service is null || !service.IsActive)
        {
            return new WaitlistResult(false, "Selected service is not active.");
        }

        var plan = await scheduleService.GetDayAvailabilityPlanAsync(doctorId, preferredDate);
        if (!plan.IsAvailable || plan.WorkingWindows.Count == 0)
        {
            return new WaitlistResult(false, plan.UnavailableReason ?? "This doctor is not scheduled on the selected date.");
        }

        var slotsResult = await availability.GetBookableSlotsAsync(
            doctorId,
            preferredDate,
            service.DurationMinutes,
            patientId: patientId,
            enforceBookingWindow: true);
        if (slotsResult.IsAvailable && slotsResult.Slots.Count > 0)
        {
            return new WaitlistResult(false, "Slots are currently available for this doctor, service, and date. Please book a slot directly.");
        }

        var duplicate = await db.WaitlistEntries
            .AsNoTracking()
            .AnyAsync(w =>
                w.PatientId == patientId &&
                w.DoctorId == doctorId &&
                w.ClinicServiceId == serviceId &&
                w.PreferredDate == preferredDate &&
                (w.Status == WaitlistStatus.Active || w.Status == WaitlistStatus.Notified));
        if (duplicate)
        {
            return new WaitlistResult(false, "This patient is already on the waitlist for that doctor, service, and date.");
        }

        var entry = new WaitlistEntry
        {
            PatientId = patientId,
            DoctorId = doctorId,
            ClinicServiceId = serviceId,
            PreferredDate = preferredDate,
            Reason = trimmedReason,
            Status = WaitlistStatus.Active,
            CreatedAtUtc = clock.UtcNow
        };

        db.WaitlistEntries.Add(entry);
        await db.SaveChangesAsync();
        return new WaitlistResult(true, EntryId: entry.Id);
    }

    public async Task<List<WaitlistEntry>> GetForPatientsAsync(IReadOnlyCollection<int> patientIds)
    {
        await ExpirePastEntriesAsync();

        if (patientIds.Count == 0)
        {
            return [];
        }

        return await db.WaitlistEntries
            .AsNoTracking()
            .Include(w => w.Patient)
            .Include(w => w.Doctor)
            .Include(w => w.ClinicService)
            .Where(w => patientIds.Contains(w.PatientId))
            .OrderBy(w => w.Status == WaitlistStatus.Active || w.Status == WaitlistStatus.Notified ? 0 : 1)
            .ThenBy(w => w.PreferredDate)
            .ThenBy(w => w.CreatedAtUtc)
            .ToListAsync();
    }

    public async Task<(bool Success, bool Forbidden, string? Error)> LeaveAsync(
        int entryId,
        IReadOnlyCollection<int> allowedPatientIds)
    {
        await ExpirePastEntriesAsync();

        var entry = await db.WaitlistEntries.FirstOrDefaultAsync(w => w.Id == entryId);
        if (entry is null)
        {
            return (false, false, "Waitlist entry not found.");
        }

        if (!allowedPatientIds.Contains(entry.PatientId))
        {
            return (false, true, "You do not have permission to modify this waitlist entry.");
        }

        if (entry.Status is WaitlistStatus.Left or WaitlistStatus.Expired)
        {
            return (false, false, "This waitlist entry is no longer active.");
        }

        entry.Status = WaitlistStatus.Left;
        await db.SaveChangesAsync();
        return (true, false, null);
    }

    public async Task<int> ExpirePastEntriesAsync(CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        var expiredEntries = await db.WaitlistEntries
            .Where(w =>
                (w.Status == WaitlistStatus.Active || w.Status == WaitlistStatus.Notified) &&
                w.PreferredDate < today)
            .ToListAsync(cancellationToken);

        if (expiredEntries.Count == 0)
        {
            return 0;
        }

        foreach (var entry in expiredEntries)
        {
            entry.Status = WaitlistStatus.Expired;
        }

        await db.SaveChangesAsync(cancellationToken);
        return expiredEntries.Count;
    }

    public async Task<WaitlistNotifyResult> NotifyMatchingEntriesForFreedSlotAsync(
        int doctorId,
        DateOnly date,
        CancellationToken cancellationToken = default)
    {
        await ExpirePastEntriesAsync(cancellationToken);

        if (date < clock.Today)
        {
            return new WaitlistNotifyResult(0, 0, 0);
        }

        var candidates = await db.WaitlistEntries
            .Include(w => w.Patient)
                .ThenInclude(p => p!.User)
            .Include(w => w.Patient)
                .ThenInclude(p => p!.GuardianUser)
            .Include(w => w.Doctor)
            .Include(w => w.ClinicService)
            .Where(w =>
                w.DoctorId == doctorId &&
                w.PreferredDate == date &&
                (w.Status == WaitlistStatus.Active || w.Status == WaitlistStatus.Notified))
            .OrderBy(w => w.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return new WaitlistNotifyResult(0, 0, 0);
        }

        var matched = 0;
        var notified = 0;
        var failed = 0;

        foreach (var entry in candidates)
        {
            if (entry.Patient is null || entry.Doctor is null || entry.ClinicService is null || !entry.ClinicService.IsActive)
            {
                continue;
            }

            var availableSlots = await availability.GetBookableSlotsAsync(
                doctorId,
                date,
                entry.ClinicService.DurationMinutes,
                patientId: entry.PatientId,
                enforceBookingWindow: true);

            if (!availableSlots.IsAvailable || availableSlots.Slots.Count == 0)
            {
                continue;
            }

            matched++;
            var recipientEmail = PatientService.ResolveNotificationEmail(entry.Patient);
            var patientName = $"{entry.Patient.FirstName} {entry.Patient.LastName}";
            var subject = $"ClinicBooking: Slot Opened for {entry.Doctor.FullName} on {date:yyyy-MM-dd}";
            var slotSummary = string.Join(", ", availableSlots.Slots.Take(5).Select(s => $"{s.Start:HH:mm}-{s.End:HH:mm}"));
            var body = $"""
                Hello {patientName},

                A matching appointment slot has just opened on your waitlisted date.
                Slots are booked on a first-come, first-served basis, so please sign in to ClinicBooking soon to reserve your time.

                Patient: {patientName}
                Doctor: {entry.Doctor.FullName} ({entry.Doctor.Specialization})
                Service: {entry.ClinicService.Name} ({entry.ClinicService.DurationMinutes} min)
                Date: {date:yyyy-MM-dd} ({clock.TimeZoneId})
                Open Slot(s): {slotSummary}

                Thank you,
                ClinicBooking
                """;

            try
            {
                await emailService.SendAsync(recipientEmail, patientName, subject, body, cancellationToken);
                entry.Status = WaitlistStatus.Notified;
                entry.LastNotifiedAtUtc = clock.UtcNow;
                entry.NotificationCount++;
                notified++;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(
                    ex,
                    "Failed to send waitlist notification for WaitlistEntryId={EntryId} to {Email}",
                    entry.Id,
                    recipientEmail);
            }
        }

        if (notified > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new WaitlistNotifyResult(matched, notified, failed);
    }
}
