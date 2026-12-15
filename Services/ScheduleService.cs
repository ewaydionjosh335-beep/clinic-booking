using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record DoctorDayScheduleInput(
    DayOfWeek DayOfWeek,
    bool IsWorkingDay,
    TimeOnly StartTime,
    TimeOnly EndTime,
    TimeOnly? BreakStartTime,
    TimeOnly? BreakEndTime);

public record AffectedAppointmentInfo(
    int AppointmentId,
    DateTime StartTime,
    DateTime EndTime,
    string DoctorName,
    string PatientName,
    string Reason,
    string ConflictReason);

public record ScheduleChangeResult(
    bool Success,
    string? Error = null,
    IReadOnlyList<AffectedAppointmentInfo>? AffectedAppointments = null)
{
    public IReadOnlyList<AffectedAppointmentInfo> Affected => AffectedAppointments ?? [];
}

public record DayAvailabilityPlan(
    bool IsAvailable,
    string? UnavailableReason,
    IReadOnlyList<(TimeOnly Start, TimeOnly End)> WorkingWindows,
    TimeOnly? ScheduleStart = null,
    TimeOnly? ScheduleEnd = null,
    TimeOnly? BreakStart = null,
    TimeOnly? BreakEnd = null);

public class ScheduleService(AppDbContext db, ClinicClock clock)
{
    public static readonly TimeOnly ClinicOpen = TimeOnly.FromTimeSpan(ClinicValidationService.ClinicOpenTime);
    public static readonly TimeOnly ClinicClose = TimeOnly.FromTimeSpan(ClinicValidationService.ClinicCloseTime);

    public static readonly DayOfWeek[] ClinicDays =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday
    ];

    public async Task<List<DoctorSchedule>> GetDoctorWeeklyScheduleAsync(int doctorId)
    {
        var saved = await db.DoctorSchedules
            .AsNoTracking()
            .Where(s => s.DoctorId == doctorId)
            .ToListAsync();

        var hasCustom = saved.Count > 0;
        var byDay = saved.ToDictionary(s => s.DayOfWeek);

        var result = new List<DoctorSchedule>(ClinicDays.Length);
        foreach (var day in ClinicDays)
        {
            if (byDay.TryGetValue(day, out var existing))
            {
                result.Add(existing);
            }
            else
            {
                result.Add(new DoctorSchedule
                {
                    DoctorId = doctorId,
                    DayOfWeek = day,
                    IsWorkingDay = !hasCustom,
                    StartTime = ClinicOpen,
                    EndTime = ClinicClose
                });
            }
        }

        return result;
    }

    public Task<bool> HasCustomScheduleAsync(int doctorId) =>
        db.DoctorSchedules.AsNoTracking().AnyAsync(s => s.DoctorId == doctorId);

    public async Task<ScheduleChangeResult> SaveDoctorScheduleAsync(
        int doctorId,
        IReadOnlyList<DoctorDayScheduleInput> days)
    {
        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == doctorId);
        if (doctor is null)
        {
            return new ScheduleChangeResult(false, "Doctor not found.");
        }

        if (days.Count == 0)
        {
            return new ScheduleChangeResult(false, "Provide schedule settings for clinic working days.");
        }

        var seenDays = new HashSet<DayOfWeek>();
        var validationErrors = new List<string>();
        var normalized = new Dictionary<DayOfWeek, DoctorDayScheduleInput>();

        foreach (var day in days)
        {
            if (!seenDays.Add(day.DayOfWeek))
            {
                validationErrors.Add($"Duplicate schedule entry for {day.DayOfWeek}.");
                continue;
            }

            if (day.DayOfWeek == DayOfWeek.Sunday)
            {
                if (day.IsWorkingDay)
                {
                    validationErrors.Add("Sunday: The clinic is closed on Sundays.");
                }
                continue;
            }

            if (!day.IsWorkingDay)
            {
                normalized[day.DayOfWeek] = day with
                {
                    StartTime = ClinicOpen,
                    EndTime = ClinicClose,
                    BreakStartTime = null,
                    BreakEndTime = null
                };
                continue;
            }

            if (day.StartTime < ClinicOpen || day.EndTime > ClinicClose)
            {
                validationErrors.Add($"{day.DayOfWeek}: Working hours must be inside clinic hours ({ClinicOpen:HH:mm} – {ClinicClose:HH:mm}).");
                continue;
            }

            if (day.EndTime <= day.StartTime)
            {
                validationErrors.Add($"{day.DayOfWeek}: End time must be after start time.");
                continue;
            }

            if ((day.EndTime - day.StartTime).TotalMinutes < ClinicValidationService.MinDurationMinutes)
            {
                validationErrors.Add($"{day.DayOfWeek}: Working hours must be at least {ClinicValidationService.MinDurationMinutes} minutes.");
                continue;
            }

            if (day.BreakStartTime.HasValue != day.BreakEndTime.HasValue)
            {
                validationErrors.Add($"{day.DayOfWeek}: Provide both break start and break end times, or leave both blank.");
                continue;
            }

            if (day.BreakStartTime.HasValue && day.BreakEndTime.HasValue)
            {
                var breakStart = day.BreakStartTime.Value;
                var breakEnd = day.BreakEndTime.Value;

                if (breakEnd <= breakStart)
                {
                    validationErrors.Add($"{day.DayOfWeek}: Break end time must be after break start time.");
                    continue;
                }

                if (breakStart <= day.StartTime || breakEnd >= day.EndTime)
                {
                    validationErrors.Add($"{day.DayOfWeek}: Break time must fall strictly inside working hours ({day.StartTime:HH:mm} – {day.EndTime:HH:mm}).");
                    continue;
                }
            }

            normalized[day.DayOfWeek] = day;
        }

        if (validationErrors.Count > 0)
        {
            return new ScheduleChangeResult(false, string.Join(" ", validationErrors));
        }

        var existingRows = await db.DoctorSchedules
            .Where(s => s.DoctorId == doctorId)
            .ToListAsync();
        var existingByDay = existingRows.ToDictionary(s => s.DayOfWeek);

        foreach (var clinicDay in ClinicDays)
        {
            var input = normalized.TryGetValue(clinicDay, out var found)
                ? found
                : new DoctorDayScheduleInput(clinicDay, false, ClinicOpen, ClinicClose, null, null);

            if (existingByDay.TryGetValue(clinicDay, out var entity))
            {
                entity.IsWorkingDay = input.IsWorkingDay;
                entity.StartTime = input.StartTime;
                entity.EndTime = input.EndTime;
                entity.BreakStartTime = input.BreakStartTime;
                entity.BreakEndTime = input.BreakEndTime;
            }
            else
            {
                db.DoctorSchedules.Add(new DoctorSchedule
                {
                    DoctorId = doctorId,
                    DayOfWeek = clinicDay,
                    IsWorkingDay = input.IsWorkingDay,
                    StartTime = input.StartTime,
                    EndTime = input.EndTime,
                    BreakStartTime = input.BreakStartTime,
                    BreakEndTime = input.BreakEndTime
                });
            }
        }

        // Remove any stray Sunday rows if they existed.
        foreach (var sundayRow in existingRows.Where(r => r.DayOfWeek == DayOfWeek.Sunday))
        {
            db.DoctorSchedules.Remove(sundayRow);
        }

        await db.SaveChangesAsync();

        var affected = await FindAppointmentsAffectedByScheduleAsync(doctorId, normalized);
        return new ScheduleChangeResult(true, AffectedAppointments: affected);
    }

    public Task<List<DoctorLeave>> GetDoctorLeavesAsync(int doctorId) =>
        db.DoctorLeaves
            .AsNoTracking()
            .Where(l => l.DoctorId == doctorId)
            .OrderBy(l => l.StartDate)
            .ThenBy(l => l.EndDate)
            .ToListAsync();

    public async Task<ScheduleChangeResult> AddDoctorLeaveAsync(
        int doctorId,
        DateOnly startDate,
        DateOnly endDate,
        string reason)
    {
        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == doctorId);
        if (doctor is null)
        {
            return new ScheduleChangeResult(false, "Doctor not found.");
        }

        if (endDate < startDate)
        {
            return new ScheduleChangeResult(false, "Leave end date must be on or after the start date.");
        }

        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            return new ScheduleChangeResult(false, "Please provide a reason for the doctor's leave.");
        }

        if (trimmedReason.Length > 200)
        {
            return new ScheduleChangeResult(false, "Leave reason cannot exceed 200 characters.");
        }

        var overlapsExisting = await db.DoctorLeaves
            .AsNoTracking()
            .AnyAsync(l => l.DoctorId == doctorId && l.StartDate <= endDate && l.EndDate >= startDate);
        if (overlapsExisting)
        {
            return new ScheduleChangeResult(false, "This doctor already has leave overlapping those dates.");
        }

        db.DoctorLeaves.Add(new DoctorLeave
        {
            DoctorId = doctorId,
            StartDate = startDate,
            EndDate = endDate,
            Reason = trimmedReason,
            CreatedAt = clock.UtcNow
        });
        await db.SaveChangesAsync();

        var affected = await FindAppointmentsAffectedByLeaveAsync(doctorId, startDate, endDate, trimmedReason);
        return new ScheduleChangeResult(true, AffectedAppointments: affected);
    }

    public async Task<(bool Deleted, string? Error)> DeleteDoctorLeaveAsync(int leaveId, int doctorId)
    {
        var leave = await db.DoctorLeaves.FirstOrDefaultAsync(l => l.Id == leaveId && l.DoctorId == doctorId);
        if (leave is null)
        {
            return (false, "Leave entry not found.");
        }

        db.DoctorLeaves.Remove(leave);
        await db.SaveChangesAsync();
        return (true, null);
    }

    public Task<List<ClinicHoliday>> GetClinicHolidaysAsync() =>
        db.ClinicHolidays
            .AsNoTracking()
            .OrderBy(h => h.Date)
            .ToListAsync();

    public async Task<ScheduleChangeResult> AddClinicHolidayAsync(DateOnly date, string name)
    {
        var trimmedName = name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            return new ScheduleChangeResult(false, "Please enter a holiday name.");
        }

        if (trimmedName.Length > 150)
        {
            return new ScheduleChangeResult(false, "Holiday name cannot exceed 150 characters.");
        }

        var exists = await db.ClinicHolidays.AsNoTracking().AnyAsync(h => h.Date == date);
        if (exists)
        {
            return new ScheduleChangeResult(false, $"A clinic holiday is already configured for {date:yyyy-MM-dd}.");
        }

        db.ClinicHolidays.Add(new ClinicHoliday
        {
            Date = date,
            Name = trimmedName,
            CreatedAt = clock.UtcNow
        });
        await db.SaveChangesAsync();

        var affected = await FindAppointmentsAffectedByHolidayAsync(date, trimmedName);
        return new ScheduleChangeResult(true, AffectedAppointments: affected);
    }

    public async Task<(bool Deleted, string? Error)> DeleteClinicHolidayAsync(int holidayId)
    {
        var holiday = await db.ClinicHolidays.FindAsync(holidayId);
        if (holiday is null)
        {
            return (false, "Clinic holiday not found.");
        }

        db.ClinicHolidays.Remove(holiday);
        await db.SaveChangesAsync();
        return (true, null);
    }

    public static DayAvailabilityPlan EvaluateDayAvailabilityPlan(
        string doctorName,
        DateOnly date,
        ClinicHoliday? holiday,
        DoctorLeave? leave,
        IReadOnlyList<DoctorSchedule> doctorSchedules)
    {
        if (holiday is not null)
        {
            return new DayAvailabilityPlan(
                false,
                $"The clinic is closed on {date:yyyy-MM-dd} ({holiday.Name}).",
                []);
        }

        if (date.DayOfWeek == DayOfWeek.Sunday)
        {
            return new DayAvailabilityPlan(
                false,
                "Appointments must be within clinic hours: Monday to Saturday, 8:00 AM to 5:00 PM.",
                []);
        }

        if (leave is not null)
        {
            return new DayAvailabilityPlan(
                false,
                $"{doctorName} is on leave on {date:yyyy-MM-dd} ({leave.Reason}).",
                []);
        }

        if (doctorSchedules.Count == 0)
        {
            return new DayAvailabilityPlan(
                true,
                null,
                [(ClinicOpen, ClinicClose)],
                ClinicOpen,
                ClinicClose);
        }

        var daySchedule = doctorSchedules.FirstOrDefault(s => s.DayOfWeek == date.DayOfWeek);
        if (daySchedule is null || !daySchedule.IsWorkingDay)
        {
            return new DayAvailabilityPlan(
                false,
                $"{doctorName} is not scheduled to work on {date.DayOfWeek}s.",
                []);
        }

        if (daySchedule.BreakStartTime.HasValue && daySchedule.BreakEndTime.HasValue)
        {
            return new DayAvailabilityPlan(
                true,
                null,
                [
                    (daySchedule.StartTime, daySchedule.BreakStartTime.Value),
                    (daySchedule.BreakEndTime.Value, daySchedule.EndTime)
                ],
                daySchedule.StartTime,
                daySchedule.EndTime,
                daySchedule.BreakStartTime.Value,
                daySchedule.BreakEndTime.Value);
        }

        return new DayAvailabilityPlan(
            true,
            null,
            [(daySchedule.StartTime, daySchedule.EndTime)],
            daySchedule.StartTime,
            daySchedule.EndTime);
    }

    public async Task<DayAvailabilityPlan> GetDayAvailabilityPlanAsync(int doctorId, DateOnly date)
    {
        var holiday = await db.ClinicHolidays
            .AsNoTracking()
            .FirstOrDefaultAsync(h => h.Date == date);
        if (holiday is not null)
        {
            return EvaluateDayAvailabilityPlan($"Doctor #{doctorId}", date, holiday, null, []);
        }

        if (date.DayOfWeek == DayOfWeek.Sunday)
        {
            return EvaluateDayAvailabilityPlan($"Doctor #{doctorId}", date, null, null, []);
        }

        var doctorName = await db.Doctors
            .AsNoTracking()
            .Where(d => d.Id == doctorId)
            .Select(d => d.FullName)
            .FirstOrDefaultAsync() ?? $"Doctor #{doctorId}";

        var leave = await db.DoctorLeaves
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.DoctorId == doctorId && l.StartDate <= date && l.EndDate >= date);
        if (leave is not null)
        {
            return EvaluateDayAvailabilityPlan(doctorName, date, null, leave, []);
        }

        var customSchedules = await db.DoctorSchedules
            .AsNoTracking()
            .Where(s => s.DoctorId == doctorId)
            .ToListAsync();

        return EvaluateDayAvailabilityPlan(doctorName, date, null, null, customSchedules);
    }

    public async Task<string?> ValidateAppointmentAgainstScheduleAsync(
        int doctorId,
        DateTime startTime,
        DateTime endTime)
    {
        var date = DateOnly.FromDateTime(startTime);
        var plan = await GetDayAvailabilityPlanAsync(doctorId, date);
        if (!plan.IsAvailable)
        {
            return plan.UnavailableReason;
        }

        var startTod = TimeOnly.FromDateTime(startTime);
        var endTod = TimeOnly.FromDateTime(endTime);

        if (plan.WorkingWindows.Any(w => startTod >= w.Start && endTod <= w.End))
        {
            return null;
        }

        if (plan.BreakStart.HasValue && plan.BreakEnd.HasValue &&
            startTod < plan.BreakEnd.Value && endTod > plan.BreakStart.Value)
        {
            return $"Selected time overlaps the doctor's break ({plan.BreakStart.Value:HH:mm} – {plan.BreakEnd.Value:HH:mm}).";
        }

        return $"Selected time is outside the doctor's working hours ({plan.ScheduleStart:HH:mm} – {plan.ScheduleEnd:HH:mm}).";
    }

    public async Task<List<AffectedAppointmentInfo>> GetCurrentlyAffectedAppointmentsForDoctorAsync(int doctorId)
    {
        var now = clock.Now;
        var upcoming = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Doctor)
            .Include(a => a.Patient)
            .Where(a => a.DoctorId == doctorId &&
                        (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed) &&
                        a.EndTime > now)
            .OrderBy(a => a.StartTime)
            .ToListAsync();

        if (upcoming.Count == 0)
        {
            return [];
        }

        var schedules = await db.DoctorSchedules
            .AsNoTracking()
            .Where(s => s.DoctorId == doctorId)
            .ToListAsync();
        var hasCustomSchedule = schedules.Count > 0;
        var scheduleByDay = schedules.ToDictionary(s => s.DayOfWeek);

        var leaves = await db.DoctorLeaves
            .AsNoTracking()
            .Where(l => l.DoctorId == doctorId)
            .ToListAsync();

        var dates = upcoming.Select(a => DateOnly.FromDateTime(a.StartTime)).Distinct().ToList();
        var holidaysByDate = await db.ClinicHolidays
            .AsNoTracking()
            .Where(h => dates.Contains(h.Date))
            .ToDictionaryAsync(h => h.Date);

        var affected = new List<AffectedAppointmentInfo>();
        foreach (var appt in upcoming)
        {
            var apptDate = DateOnly.FromDateTime(appt.StartTime);
            string? reason = null;

            if (holidaysByDate.TryGetValue(apptDate, out var holiday))
            {
                reason = $"Clinic holiday: {holiday.Name}";
            }
            else if (leaves.FirstOrDefault(l => l.StartDate <= apptDate && l.EndDate >= apptDate) is { } leave)
            {
                reason = $"Doctor leave: {leave.Reason}";
            }
            else if (hasCustomSchedule)
            {
                reason = GetScheduleMismatchReason(appt, scheduleByDay);
            }

            if (reason is not null)
            {
                affected.Add(ToAffectedInfo(appt, reason));
            }
        }

        return affected;
    }

    public async Task<Dictionary<int, int>> GetAffectedCountsByLeaveAsync(int doctorId, IReadOnlyList<DoctorLeave> leaves)
    {
        var counts = new Dictionary<int, int>();
        if (leaves.Count == 0)
        {
            return counts;
        }

        var now = clock.Now;
        var upcoming = await db.Appointments
            .AsNoTracking()
            .Where(a => a.DoctorId == doctorId &&
                        (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed) &&
                        a.EndTime > now)
            .Select(a => new { a.StartTime, a.EndTime })
            .ToListAsync();

        foreach (var leave in leaves)
        {
            var rangeStart = leave.StartDate.ToDateTime(TimeOnly.MinValue);
            var rangeEndExclusive = leave.EndDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
            counts[leave.Id] = upcoming.Count(a => a.StartTime < rangeEndExclusive && a.EndTime > rangeStart);
        }

        return counts;
    }

    public async Task<Dictionary<int, int>> GetAffectedCountsByHolidayAsync(IReadOnlyList<ClinicHoliday> holidays)
    {
        var counts = new Dictionary<int, int>();
        if (holidays.Count == 0)
        {
            return counts;
        }

        var now = clock.Now;
        var upcomingDates = await db.Appointments
            .AsNoTracking()
            .Where(a => (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed) && a.EndTime > now)
            .Select(a => a.StartTime)
            .ToListAsync();

        var countByDate = upcomingDates
            .GroupBy(DateOnly.FromDateTime)
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var holiday in holidays)
        {
            counts[holiday.Id] = countByDate.GetValueOrDefault(holiday.Date, 0);
        }

        return counts;
    }

    public async Task<List<AffectedAppointmentInfo>> GetCurrentlyAffectedAppointmentsForHolidaysAsync()
    {
        var now = clock.Now;
        var holidays = await db.ClinicHolidays.AsNoTracking().ToListAsync();
        if (holidays.Count == 0)
        {
            return [];
        }

        var holidayByDate = holidays.ToDictionary(h => h.Date);
        var upcoming = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Doctor)
            .Include(a => a.Patient)
            .Where(a => (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed) && a.EndTime > now)
            .OrderBy(a => a.StartTime)
            .ToListAsync();

        var affected = new List<AffectedAppointmentInfo>();
        foreach (var appt in upcoming)
        {
            var date = DateOnly.FromDateTime(appt.StartTime);
            if (holidayByDate.TryGetValue(date, out var holiday))
            {
                affected.Add(ToAffectedInfo(appt, $"Clinic holiday: {holiday.Name}"));
            }
        }

        return affected;
    }

    private async Task<List<AffectedAppointmentInfo>> FindAppointmentsAffectedByScheduleAsync(
        int doctorId,
        Dictionary<DayOfWeek, DoctorDayScheduleInput> scheduleByDay)
    {
        var now = clock.Now;
        var upcoming = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Doctor)
            .Include(a => a.Patient)
            .Where(a => a.DoctorId == doctorId &&
                        (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed) &&
                        a.EndTime > now)
            .OrderBy(a => a.StartTime)
            .ToListAsync();

        var asEntities = scheduleByDay.ToDictionary(
            kvp => kvp.Key,
            kvp => new DoctorSchedule
            {
                DayOfWeek = kvp.Key,
                IsWorkingDay = kvp.Value.IsWorkingDay,
                StartTime = kvp.Value.StartTime,
                EndTime = kvp.Value.EndTime,
                BreakStartTime = kvp.Value.BreakStartTime,
                BreakEndTime = kvp.Value.BreakEndTime
            });

        var affected = new List<AffectedAppointmentInfo>();
        foreach (var appt in upcoming)
        {
            var mismatch = GetScheduleMismatchReason(appt, asEntities);
            if (mismatch is not null)
            {
                affected.Add(ToAffectedInfo(appt, mismatch));
            }
        }

        return affected;
    }

    private async Task<List<AffectedAppointmentInfo>> FindAppointmentsAffectedByLeaveAsync(
        int doctorId,
        DateOnly startDate,
        DateOnly endDate,
        string leaveReason)
    {
        var now = clock.Now;
        var rangeStart = startDate.ToDateTime(TimeOnly.MinValue);
        var rangeEndExclusive = endDate.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var matching = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Doctor)
            .Include(a => a.Patient)
            .Where(a => a.DoctorId == doctorId &&
                        (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed) &&
                        a.EndTime > now &&
                        a.StartTime < rangeEndExclusive &&
                        a.EndTime > rangeStart)
            .OrderBy(a => a.StartTime)
            .ToListAsync();

        return matching.Select(a => ToAffectedInfo(a, $"Doctor leave: {leaveReason}")).ToList();
    }

    private async Task<List<AffectedAppointmentInfo>> FindAppointmentsAffectedByHolidayAsync(
        DateOnly date,
        string holidayName)
    {
        var now = clock.Now;
        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEndExclusive = dayStart.AddDays(1);

        var matching = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Doctor)
            .Include(a => a.Patient)
            .Where(a => (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed) &&
                        a.EndTime > now &&
                        a.StartTime < dayEndExclusive &&
                        a.EndTime > dayStart)
            .OrderBy(a => a.StartTime)
            .ToListAsync();

        return matching.Select(a => ToAffectedInfo(a, $"Clinic holiday: {holidayName}")).ToList();
    }

    private static string? GetScheduleMismatchReason(
        Appointment appt,
        Dictionary<DayOfWeek, DoctorSchedule> scheduleByDay)
    {
        var day = appt.StartTime.DayOfWeek;
        if (!scheduleByDay.TryGetValue(day, out var sched) || !sched.IsWorkingDay)
        {
            return $"Doctor does not work on {day}s";
        }

        var startTod = TimeOnly.FromDateTime(appt.StartTime);
        var endTod = TimeOnly.FromDateTime(appt.EndTime);

        if (startTod < sched.StartTime || endTod > sched.EndTime)
        {
            return $"Outside working hours ({sched.StartTime:HH:mm} – {sched.EndTime:HH:mm})";
        }

        if (sched.BreakStartTime.HasValue && sched.BreakEndTime.HasValue &&
            startTod < sched.BreakEndTime.Value && endTod > sched.BreakStartTime.Value)
        {
            return $"Overlaps break ({sched.BreakStartTime.Value:HH:mm} – {sched.BreakEndTime.Value:HH:mm})";
        }

        return null;
    }

    private static AffectedAppointmentInfo ToAffectedInfo(Appointment appt, string conflictReason) =>
        new(
            appt.Id,
            appt.StartTime,
            appt.EndTime,
            appt.Doctor?.FullName ?? $"Doctor #{appt.DoctorId}",
            appt.Patient is null ? $"Patient #{appt.PatientId}" : $"{appt.Patient.FirstName} {appt.Patient.LastName}",
            appt.Reason,
            conflictReason);
}
