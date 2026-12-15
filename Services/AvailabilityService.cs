using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Services;

public record TimeSlot(DateTime Start, DateTime End);

public record BookableSlotsResult(
    bool IsAvailable,
    string? Message,
    IReadOnlyList<TimeSlot> Slots,
    bool IsRuleBlocked = false);

public class AvailabilityService(
    AppDbContext db,
    ClinicClock clock,
    ScheduleService? scheduleService = null,
    IOptions<ClinicOptions>? options = null,
    ServiceBookingRuleService? bookingRuleService = null)
{
    private readonly ScheduleService _scheduleService = scheduleService ?? new ScheduleService(db, clock);
    private readonly ClinicOptions _options = options?.Value ?? new ClinicOptions();
    private readonly ServiceBookingRuleService _bookingRuleService = bookingRuleService ?? new ServiceBookingRuleService(db, clock);

    public int MinimumNoticeMinutes => Math.Max(0, _options.MinimumNoticeMinutes);
    public int BookingWindowDays => Math.Max(1, _options.BookingWindowDays);
    public int SlotIntervalMinutes => _options.SlotIntervalMinutes is >= 5 and <= 60 ? _options.SlotIntervalMinutes : 15;

    public static bool Overlaps(
        DateTime newStart,
        DateTime newEnd,
        DateTime existingStart,
        DateTime existingEnd) =>
        newStart < existingEnd && newEnd > existingStart;

    public static string FormatNoticeDuration(int minutes)
    {
        if (minutes <= 0)
        {
            return "0 minutes";
        }

        if (minutes % 60 == 0)
        {
            var hours = minutes / 60;
            return hours == 1 ? "1 hour" : $"{hours} hours";
        }

        return $"{minutes} minutes";
    }

    public string? ValidateBookingWindow(DateTime startTime, DateTime? now = null)
    {
        var referenceNow = now ?? clock.Now;
        var minStart = referenceNow.AddMinutes(MinimumNoticeMinutes);
        if (startTime < minStart)
        {
            return MinimumNoticeMinutes > 0
                ? $"Appointments must be booked at least {FormatNoticeDuration(MinimumNoticeMinutes)} in advance."
                : "Appointment start time must be in the future.";
        }

        var maxDate = DateOnly.FromDateTime(referenceNow).AddDays(BookingWindowDays);
        if (DateOnly.FromDateTime(startTime) > maxDate)
        {
            return $"Appointments can only be booked up to {BookingWindowDays} days in advance (through {maxDate:yyyy-MM-dd}).";
        }

        return null;
    }

    public Task<string?> ValidateDoctorScheduleAsync(int doctorId, DateTime startTime, DateTime endTime) =>
        _scheduleService.ValidateAppointmentAgainstScheduleAsync(doctorId, startTime, endTime);

    public async Task<string?> FindConflictAsync(
        int doctorId,
        int patientId,
        DateTime startTime,
        DateTime endTime,
        int? excludeAppointmentId = null,
        bool hidePatientDetails = false,
        int? allowGroupSessionId = null)
    {
        var conflict = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Doctor)
            .Include(a => a.Patient)
            .Where(a =>
                a.Status != AppointmentStatus.Cancelled &&
                (!excludeAppointmentId.HasValue || a.Id != excludeAppointmentId.Value) &&
                (a.PatientId == patientId ||
                 (a.DoctorId == doctorId && (!allowGroupSessionId.HasValue || a.GroupSessionId != allowGroupSessionId.Value))) &&
                startTime < a.EndTime &&
                endTime > a.StartTime)
            .OrderBy(a => a.StartTime)
            .FirstOrDefaultAsync();

        if (conflict is not null)
        {
            var timeRange = $"{conflict.StartTime:yyyy-MM-dd HH:mm} to {conflict.EndTime:HH:mm}";
            var doctorName = conflict.Doctor?.FullName ?? $"Doctor #{conflict.DoctorId}";

            if (hidePatientDetails)
            {
                if (conflict.PatientId == patientId)
                {
                    return $"You already have an appointment from {timeRange}.";
                }

                return $"{doctorName} is unavailable from {timeRange}.";
            }

            var patientName = conflict.Patient is null
                ? $"Patient #{conflict.PatientId}"
                : $"{conflict.Patient.FirstName} {conflict.Patient.LastName}";

            if (conflict.DoctorId == doctorId && conflict.PatientId == patientId)
            {
                return $"{doctorName} and {patientName} already have an appointment from {timeRange}.";
            }

            if (conflict.DoctorId == doctorId)
            {
                return $"{doctorName} already has an appointment from {timeRange}.";
            }

            return $"Patient {patientName} already has an appointment from {timeRange}.";
        }

        // Check doctor overlap against non-cancelled group sessions (even with 0 booked seats).
        var sessionConflict = await db.GroupSessions
            .AsNoTracking()
            .Include(g => g.Doctor)
            .Include(g => g.ClinicService)
            .Where(g =>
                !g.IsCancelled &&
                g.DoctorId == doctorId &&
                (!allowGroupSessionId.HasValue || g.Id != allowGroupSessionId.Value) &&
                startTime < g.EndTime &&
                endTime > g.StartTime)
            .OrderBy(g => g.StartTime)
            .FirstOrDefaultAsync();

        if (sessionConflict is not null)
        {
            var timeRange = $"{sessionConflict.StartTime:yyyy-MM-dd HH:mm} to {sessionConflict.EndTime:HH:mm}";
            var doctorName = sessionConflict.Doctor?.FullName ?? $"Doctor #{sessionConflict.DoctorId}";
            if (hidePatientDetails)
            {
                return $"{doctorName} is unavailable from {timeRange}.";
            }

            var serviceName = sessionConflict.ClinicService?.Name ?? "group session";
            return $"{doctorName} already has a group session ({serviceName}) from {timeRange}.";
        }

        return null;
    }

    public async Task<BookableSlotsResult> GetBookableSlotsAsync(
        int doctorId,
        DateOnly date,
        int durationMinutes,
        int? patientId = null,
        int? excludeAppointmentId = null,
        bool enforceBookingWindow = true,
        DateTime? now = null,
        int? clinicServiceId = null,
        bool isPatientActor = true)
    {
        if (durationMinutes < ClinicValidationService.MinDurationMinutes ||
            durationMinutes > ClinicValidationService.MaxDurationMinutes)
        {
            return new BookableSlotsResult(
                false,
                $"Service duration must be between {ClinicValidationService.MinDurationMinutes} and {ClinicValidationService.MaxDurationMinutes} minutes.",
                []);
        }

        var doctor = await db.Doctors
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == doctorId);
        if (doctor is null || !doctor.IsActive)
        {
            return new BookableSlotsResult(false, "Selected doctor is not available for new bookings.", []);
        }

        var effectiveNoticeMinutes = MinimumNoticeMinutes;
        var effectiveMaxAdvanceDays = BookingWindowDays;

        if (clinicServiceId.HasValue)
        {
            var service = await db.ClinicServices
                .AsNoTracking()
                .Include(s => s.ServiceDoctors)
                .FirstOrDefaultAsync(s => s.Id == clinicServiceId.Value);

            if (service is null || !service.IsActive)
            {
                return new BookableSlotsResult(false, "Selected service is not active.", [], IsRuleBlocked: true);
            }

            if (service.IsGroupService)
            {
                return new BookableSlotsResult(
                    false,
                    $"{service.Name} is a group service. Please book a seat in an upcoming group session.",
                    [],
                    IsRuleBlocked: true);
            }

            var ruleEval = await _bookingRuleService.EvaluateAsync(
                service,
                doctorId,
                patientId,
                isPatientActor,
                startTime: null,
                globalMinimumNoticeMinutes: MinimumNoticeMinutes,
                globalBookingWindowDays: BookingWindowDays,
                now: now,
                staffOverrideReason: null,
                excludeAppointmentId: excludeAppointmentId);

            if (!ruleEval.IsAllowed)
            {
                return new BookableSlotsResult(false, ruleEval.Error, [], IsRuleBlocked: true);
            }

            effectiveNoticeMinutes = ServiceBookingRuleService.GetEffectiveMinimumNoticeMinutes(service, MinimumNoticeMinutes);
            effectiveMaxAdvanceDays = ServiceBookingRuleService.GetEffectiveMaxAdvanceDays(service, BookingWindowDays);
        }

        var referenceNow = now ?? clock.Now;
        var today = DateOnly.FromDateTime(referenceNow);

        if (enforceBookingWindow)
        {
            if (date < today)
            {
                return new BookableSlotsResult(false, "Please select today or a future date.", []);
            }

            var maxDate = today.AddDays(effectiveMaxAdvanceDays);
            if (date > maxDate)
            {
                return new BookableSlotsResult(
                    false,
                    $"Appointments can only be booked up to {effectiveMaxAdvanceDays} days in advance (through {maxDate:yyyy-MM-dd}).",
                    [],
                    IsRuleBlocked: clinicServiceId.HasValue);
            }
        }

        var plan = await _scheduleService.GetDayAvailabilityPlanAsync(doctorId, date);
        if (!plan.IsAvailable || plan.WorkingWindows.Count == 0)
        {
            return new BookableSlotsResult(false, plan.UnavailableReason ?? "Doctor is not available on this date.", []);
        }

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEnd = dayStart.AddDays(1);

        var booked = await db.Appointments
            .AsNoTracking()
            .Where(a =>
                a.Status != AppointmentStatus.Cancelled &&
                (!excludeAppointmentId.HasValue || a.Id != excludeAppointmentId.Value) &&
                (a.DoctorId == doctorId || (patientId.HasValue && a.PatientId == patientId.Value)) &&
                a.StartTime < dayEnd &&
                a.EndTime > dayStart)
            .Select(a => new TimeSlot(a.StartTime, a.EndTime))
            .ToListAsync();

        var groupBlocks = await db.GroupSessions
            .AsNoTracking()
            .Where(g =>
                !g.IsCancelled &&
                g.DoctorId == doctorId &&
                g.StartTime < dayEnd &&
                g.EndTime > dayStart)
            .Select(g => new TimeSlot(g.StartTime, g.EndTime))
            .ToListAsync();

        booked.AddRange(groupBlocks);

        var earliestStart = enforceBookingWindow
            ? referenceNow.AddMinutes(effectiveNoticeMinutes)
            : referenceNow;

        var step = TimeSpan.FromMinutes(SlotIntervalMinutes);
        var duration = TimeSpan.FromMinutes(durationMinutes);
        var slots = new List<TimeSlot>();
        var skippedForNoticeOnly = false;

        foreach (var (windowStartTime, windowEndTime) in plan.WorkingWindows)
        {
            var windowOpen = date.ToDateTime(windowStartTime);
            var windowClose = date.ToDateTime(windowEndTime);

            for (var cursor = windowOpen; cursor.Add(duration) <= windowClose; cursor = cursor.Add(step))
            {
                var slotEnd = cursor.Add(duration);

                if (enforceBookingWindow)
                {
                    if (cursor < earliestStart)
                    {
                        if (!booked.Any(b => Overlaps(cursor, slotEnd, b.Start, b.End)))
                        {
                            skippedForNoticeOnly = true;
                        }
                        continue;
                    }
                }
                else if (cursor <= referenceNow)
                {
                    continue;
                }

                if (booked.Any(b => Overlaps(cursor, slotEnd, b.Start, b.End)))
                {
                    continue;
                }

                slots.Add(new TimeSlot(cursor, slotEnd));
            }
        }

        if (slots.Count == 0)
        {
            var emptyMessage = enforceBookingWindow && skippedForNoticeOnly && effectiveNoticeMinutes > 0
                ? $"No available slots remaining on {date:yyyy-MM-dd} (bookings require at least {FormatNoticeDuration(effectiveNoticeMinutes)}' notice)."
                : $"No available slots for this doctor and service on {date:yyyy-MM-dd}.";
            return new BookableSlotsResult(false, emptyMessage, []);
        }

        return new BookableSlotsResult(true, null, slots);
    }

    public async Task<List<TimeSlot>> GetAvailableSlotsAsync(
        int doctorId,
        DateOnly date,
        int? excludeAppointmentId = null,
        DateTime? now = null)
    {
        var plan = await _scheduleService.GetDayAvailabilityPlanAsync(doctorId, date);
        if (!plan.IsAvailable || plan.WorkingWindows.Count == 0)
        {
            return [];
        }

        var referenceNow = now ?? clock.Now;
        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEnd = dayStart.AddDays(1);

        var booked = await db.Appointments
            .AsNoTracking()
            .Where(a =>
                a.DoctorId == doctorId &&
                a.Status != AppointmentStatus.Cancelled &&
                (!excludeAppointmentId.HasValue || a.Id != excludeAppointmentId.Value) &&
                a.StartTime < dayEnd &&
                a.EndTime > dayStart)
            .Select(a => new TimeSlot(a.StartTime, a.EndTime))
            .ToListAsync();

        var groupBlocks = await db.GroupSessions
            .AsNoTracking()
            .Where(g =>
                !g.IsCancelled &&
                g.DoctorId == doctorId &&
                g.StartTime < dayEnd &&
                g.EndTime > dayStart)
            .Select(g => new TimeSlot(g.StartTime, g.EndTime))
            .ToListAsync();

        booked.AddRange(groupBlocks);
        booked = booked.OrderBy(b => b.Start).ToList();

        var minDuration = TimeSpan.FromMinutes(ClinicValidationService.MinDurationMinutes);
        var slots = new List<TimeSlot>();

        foreach (var (windowStartTime, windowEndTime) in plan.WorkingWindows)
        {
            var windowOpen = date.ToDateTime(windowStartTime);
            var windowClose = date.ToDateTime(windowEndTime);

            var cursor = windowOpen;
            if (referenceNow > cursor)
            {
                // Round up to the next whole minute so displayed slots are strictly in the future.
                var nextMinute = new DateTime(
                    referenceNow.Year, referenceNow.Month, referenceNow.Day,
                    referenceNow.Hour, referenceNow.Minute, 0).AddMinutes(1);
                if (nextMinute > cursor)
                {
                    cursor = nextMinute;
                }
            }

            if (cursor >= windowClose)
            {
                continue;
            }

            foreach (var appt in booked)
            {
                if (appt.End <= cursor)
                {
                    continue;
                }

                if (appt.Start >= windowClose)
                {
                    break;
                }

                if (appt.Start > cursor)
                {
                    var freeEnd = appt.Start < windowClose ? appt.Start : windowClose;
                    if (freeEnd - cursor >= minDuration)
                    {
                        slots.Add(new TimeSlot(cursor, freeEnd));
                    }
                }

                if (appt.End > cursor)
                {
                    cursor = appt.End;
                }

                if (cursor >= windowClose)
                {
                    break;
                }
            }

            if (windowClose - cursor >= minDuration)
            {
                slots.Add(new TimeSlot(cursor, windowClose));
            }
        }

        return slots;
    }
}
