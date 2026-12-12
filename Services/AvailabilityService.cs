using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record TimeSlot(DateTime Start, DateTime End);

public class AvailabilityService(AppDbContext db, ClinicClock clock)
{
    public static bool Overlaps(
        DateTime newStart,
        DateTime newEnd,
        DateTime existingStart,
        DateTime existingEnd) =>
        newStart < existingEnd && newEnd > existingStart;

    public async Task<string?> FindConflictAsync(
        int doctorId,
        int patientId,
        DateTime startTime,
        DateTime endTime,
        int? excludeAppointmentId = null,
        bool hidePatientDetails = false)
    {
        var conflict = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Doctor)
            .Include(a => a.Patient)
            .Where(a =>
                a.Status != AppointmentStatus.Cancelled &&
                (!excludeAppointmentId.HasValue || a.Id != excludeAppointmentId.Value) &&
                (a.DoctorId == doctorId || a.PatientId == patientId) &&
                startTime < a.EndTime &&
                endTime > a.StartTime)
            .OrderBy(a => a.StartTime)
            .FirstOrDefaultAsync();

        if (conflict is null)
        {
            return null;
        }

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

    public async Task<List<TimeSlot>> GetAvailableSlotsAsync(
        int doctorId,
        DateOnly date,
        int? excludeAppointmentId = null,
        DateTime? now = null)
    {
        if (date.DayOfWeek == DayOfWeek.Sunday)
        {
            return [];
        }

        var dayOpen = date.ToDateTime(TimeOnly.FromTimeSpan(ClinicValidationService.ClinicOpenTime));
        var dayClose = date.ToDateTime(TimeOnly.FromTimeSpan(ClinicValidationService.ClinicCloseTime));
        var referenceNow = now ?? clock.Now;

        var cursor = dayOpen;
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

        if (cursor >= dayClose)
        {
            return [];
        }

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
            .OrderBy(a => a.StartTime)
            .Select(a => new { a.StartTime, a.EndTime })
            .ToListAsync();

        var minDuration = TimeSpan.FromMinutes(ClinicValidationService.MinDurationMinutes);
        var slots = new List<TimeSlot>();

        foreach (var appt in booked)
        {
            if (appt.StartTime > cursor)
            {
                var freeEnd = appt.StartTime < dayClose ? appt.StartTime : dayClose;
                if (freeEnd - cursor >= minDuration)
                {
                    slots.Add(new TimeSlot(cursor, freeEnd));
                }
            }

            if (appt.EndTime > cursor)
            {
                cursor = appt.EndTime;
            }

            if (cursor >= dayClose)
            {
                break;
            }
        }

        if (dayClose - cursor >= minDuration)
        {
            slots.Add(new TimeSlot(cursor, dayClose));
        }

        return slots;
    }
}
