using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public enum CalendarViewMode
{
    Day,
    Week
}

public enum UnavailableBlockKind
{
    Break,
    Leave,
    Holiday,
    NonWorking
}

public enum CalendarAgendaItemKind
{
    Appointment,
    GroupSession,
    Unavailable,
    OpenSlot
}

public record CalendarGroupSessionItem(
    int Id,
    int DoctorId,
    string ServiceName,
    DateTime StartTime,
    DateTime EndTime,
    int BookedCount,
    int Capacity,
    bool IsCancelled,
    int StartRow,
    int RowSpan,
    bool IsCompact)
{
    public string SeatCountLabel => $"{BookedCount} of {Capacity}";
    public bool IsFull => BookedCount >= Capacity;
}

public record CalendarAppointmentItem(
    int Id,
    string BookingReference,
    int DoctorId,
    string PatientName,
    string ServiceName,
    string Reason,
    DateTime StartTime,
    DateTime EndTime,
    AppointmentStatus Status,
    int StartRow,
    int RowSpan,
    bool IsCompact);

public record CalendarUnavailableBlock(
    UnavailableBlockKind Kind,
    TimeOnly StartTime,
    TimeOnly EndTime,
    string Label,
    string? Detail,
    int StartRow,
    int RowSpan);

public record CalendarEmptySlot(
    DateOnly Date,
    int DoctorId,
    TimeOnly StartTime,
    TimeOnly EndTime,
    int StartRow,
    int RowSpan,
    bool IsBookable);

public record CalendarAgendaItem(
    CalendarAgendaItemKind Kind,
    TimeOnly StartTime,
    TimeOnly EndTime,
    CalendarAppointmentItem? Appointment = null,
    CalendarUnavailableBlock? Unavailable = null,
    bool IsBookable = false,
    CalendarGroupSessionItem? GroupSession = null);

public record CalendarColumn(
    DateOnly Date,
    int DoctorId,
    string DoctorName,
    string DoctorSpecialization,
    string HeaderTitle,
    string? HeaderSubtitle,
    bool IsToday,
    bool IsClosedDay,
    IReadOnlyList<CalendarAppointmentItem> Appointments,
    IReadOnlyList<CalendarUnavailableBlock> UnavailableBlocks,
    IReadOnlyList<CalendarEmptySlot> EmptySlots,
    IReadOnlyList<CalendarAgendaItem> AgendaItems,
    IReadOnlyList<CalendarGroupSessionItem>? GroupSessions = null)
{
    public IReadOnlyList<CalendarGroupSessionItem> Sessions => GroupSessions ?? [];
}

public record CalendarTimeLabel(
    TimeOnly Time,
    int StartRow,
    bool IsHour);

public record CalendarViewData(
    CalendarViewMode Mode,
    DateOnly SelectedDate,
    DateOnly RangeStart,
    DateOnly RangeEnd,
    DateOnly PreviousDate,
    DateOnly NextDate,
    DateOnly Today,
    int SlotIntervalMinutes,
    int TotalRows,
    IReadOnlyList<CalendarTimeLabel> TimeLabels,
    IReadOnlyList<Doctor> ActiveDoctors,
    Doctor? SelectedDoctor,
    IReadOnlyList<CalendarColumn> Columns,
    CalendarColumn? MobileDayColumn,
    bool IncludeCancelled,
    bool CanBookFromSlots = true);

public class CalendarService(
    AppDbContext db,
    ClinicClock clock,
    AvailabilityService availabilityService)
{
    public const int GridSlotMinutes = 15;

    private static readonly TimeOnly ClinicOpen = ScheduleService.ClinicOpen;
    private static readonly TimeOnly ClinicClose = ScheduleService.ClinicClose;
    private static readonly int TotalGridRows =
        (int)((ClinicClose - ClinicOpen).TotalMinutes / GridSlotMinutes);

    public static DateOnly GetWeekStart(DateOnly date)
    {
        var daysSinceMonday = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return date.AddDays(-daysSinceMonday);
    }

    public static CalendarViewMode ParseViewMode(string? view) =>
        string.Equals(view, "week", StringComparison.OrdinalIgnoreCase)
            ? CalendarViewMode.Week
            : CalendarViewMode.Day;

    public async Task<CalendarViewData> GetCalendarAsync(
        CalendarViewMode mode,
        DateOnly? date = null,
        int? doctorId = null,
        bool includeCancelled = false,
        int? restrictToDoctorId = null,
        bool canBookFromSlots = true)
    {
        var now = clock.Now;
        var today = clock.Today;
        var selectedDate = date ?? today;

        DateOnly rangeStart;
        DateOnly rangeEnd;
        DateOnly prevDate;
        DateOnly nextDate;

        if (mode == CalendarViewMode.Week)
        {
            rangeStart = GetWeekStart(selectedDate);
            rangeEnd = rangeStart.AddDays(6);
            prevDate = rangeStart.AddDays(-7);
            nextDate = rangeStart.AddDays(7);
        }
        else
        {
            rangeStart = selectedDate;
            rangeEnd = selectedDate;
            prevDate = selectedDate.AddDays(-1);
            nextDate = selectedDate.AddDays(1);
        }

        List<Doctor> activeDoctors;
        Doctor? selectedDoctor;
        if (restrictToDoctorId.HasValue)
        {
            // Doctor-scoped calendar: ignore any external doctorId and load only this doctor.
            activeDoctors = await db.Doctors
                .AsNoTracking()
                .Where(d => d.Id == restrictToDoctorId.Value)
                .ToListAsync();
            selectedDoctor = activeDoctors.FirstOrDefault();
        }
        else
        {
            activeDoctors = await db.Doctors
                .AsNoTracking()
                .Where(d => d.IsActive)
                .OrderBy(d => d.FullName)
                .ToListAsync();

            selectedDoctor = doctorId.HasValue
                ? activeDoctors.FirstOrDefault(d => d.Id == doctorId.Value) ?? activeDoctors.FirstOrDefault()
                : activeDoctors.FirstOrDefault();
        }

        var timeLabels = BuildTimeLabels();

        if (activeDoctors.Count == 0)
        {
            return new CalendarViewData(
                mode,
                selectedDate,
                rangeStart,
                rangeEnd,
                prevDate,
                nextDate,
                today,
                GridSlotMinutes,
                TotalGridRows,
                timeLabels,
                activeDoctors,
                null,
                [],
                null,
                includeCancelled,
                canBookFromSlots);
        }

        var targetDoctorIds = mode == CalendarViewMode.Week && selectedDoctor is not null
            ? new List<int> { selectedDoctor.Id }
            : activeDoctors.Select(d => d.Id).ToList();

        var rangeStartDateTime = rangeStart.ToDateTime(TimeOnly.MinValue);
        var rangeEndExclusive = rangeEnd.AddDays(1).ToDateTime(TimeOnly.MinValue);

        // Indexed range queries: IX_Appointments_DoctorId_StartTime, IX_ClinicHolidays_Date,
        // IX_DoctorLeaves_DoctorId_StartDate_EndDate, IX_DoctorSchedules_DoctorId_DayOfWeek.
        var appointmentsQuery = db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
            .Include(a => a.ClinicService)
            .Where(a =>
                a.GroupSessionId == null &&
                targetDoctorIds.Contains(a.DoctorId) &&
                a.StartTime >= rangeStartDateTime &&
                a.StartTime < rangeEndExclusive);

        if (!includeCancelled)
        {
            appointmentsQuery = appointmentsQuery.Where(a => a.Status != AppointmentStatus.Cancelled);
        }

        var appointments = await appointmentsQuery
            .OrderBy(a => a.StartTime)
            .ThenBy(a => a.Id)
            .ToListAsync();

        var groupSessionsQuery = db.GroupSessions
            .AsNoTracking()
            .Include(g => g.ClinicService)
            .Include(g => g.Appointments)
            .Where(g =>
                targetDoctorIds.Contains(g.DoctorId) &&
                g.StartTime >= rangeStartDateTime &&
                g.StartTime < rangeEndExclusive);

        if (!includeCancelled)
        {
            groupSessionsQuery = groupSessionsQuery.Where(g => !g.IsCancelled);
        }

        var groupSessions = await groupSessionsQuery
            .OrderBy(g => g.StartTime)
            .ThenBy(g => g.Id)
            .ToListAsync();

        var holidaysByDate = await db.ClinicHolidays
            .AsNoTracking()
            .Where(h => h.Date >= rangeStart && h.Date <= rangeEnd)
            .ToDictionaryAsync(h => h.Date);

        var leaves = await db.DoctorLeaves
            .AsNoTracking()
            .Where(l =>
                targetDoctorIds.Contains(l.DoctorId) &&
                l.StartDate <= rangeEnd &&
                l.EndDate >= rangeStart)
            .ToListAsync();

        var schedules = await db.DoctorSchedules
            .AsNoTracking()
            .Where(s => targetDoctorIds.Contains(s.DoctorId))
            .ToListAsync();

        var schedulesByDoctor = schedules
            .GroupBy(s => s.DoctorId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<DoctorSchedule>)g.ToList());

        var leavesByDoctor = leaves
            .GroupBy(l => l.DoctorId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var appointmentsByDoctorAndDate = appointments
            .GroupBy(a => (a.DoctorId, Date: DateOnly.FromDateTime(a.StartTime)))
            .ToDictionary(g => g.Key, g => g.ToList());

        var sessionsByDoctorAndDate = groupSessions
            .GroupBy(g => (g.DoctorId, Date: DateOnly.FromDateTime(g.StartTime)))
            .ToDictionary(g => g.Key, g => g.ToList());

        var columns = new List<CalendarColumn>();

        if (mode == CalendarViewMode.Day)
        {
            foreach (var doctor in activeDoctors)
            {
                columns.Add(BuildColumn(
                    selectedDate,
                    doctor,
                    headerTitle: doctor.FullName,
                    headerSubtitle: doctor.Specialization,
                    today: today,
                    now: now,
                    holidaysByDate: holidaysByDate,
                    leavesByDoctor: leavesByDoctor,
                    schedulesByDoctor: schedulesByDoctor,
                    appointmentsByDoctorAndDate: appointmentsByDoctorAndDate,
                    sessionsByDoctorAndDate: sessionsByDoctorAndDate));
            }
        }
        else if (selectedDoctor is not null)
        {
            for (var currentDate = rangeStart; currentDate <= rangeEnd; currentDate = currentDate.AddDays(1))
            {
                columns.Add(BuildColumn(
                    currentDate,
                    selectedDoctor,
                    headerTitle: currentDate.ToString("ddd"),
                    headerSubtitle: currentDate.ToString("MMM d"),
                    today: today,
                    now: now,
                    holidaysByDate: holidaysByDate,
                    leavesByDoctor: leavesByDoctor,
                    schedulesByDoctor: schedulesByDoctor,
                    appointmentsByDoctorAndDate: appointmentsByDoctorAndDate,
                    sessionsByDoctorAndDate: sessionsByDoctorAndDate));
            }
        }

        CalendarColumn? mobileDayColumn = null;
        if (mode == CalendarViewMode.Day && columns.Count > 0)
        {
            mobileDayColumn = selectedDoctor is not null
                ? columns.FirstOrDefault(c => c.DoctorId == selectedDoctor.Id) ?? columns[0]
                : columns[0];
        }

        return new CalendarViewData(
            mode,
            selectedDate,
            rangeStart,
            rangeEnd,
            prevDate,
            nextDate,
            today,
            GridSlotMinutes,
            TotalGridRows,
            timeLabels,
            activeDoctors,
            selectedDoctor,
            columns,
            mobileDayColumn,
            includeCancelled,
            canBookFromSlots);
    }

    public static IReadOnlyList<CalendarUnavailableBlock> BuildUnavailableBlocks(
        DateOnly date,
        DayAvailabilityPlan plan,
        ClinicHoliday? holiday,
        DoctorLeave? leave)
    {
        if (!plan.IsAvailable)
        {
            UnavailableBlockKind kind;
            string label;
            string? detail;

            if (holiday is not null)
            {
                kind = UnavailableBlockKind.Holiday;
                label = "Holiday";
                detail = holiday.Name;
            }
            else if (date.DayOfWeek == DayOfWeek.Sunday)
            {
                kind = UnavailableBlockKind.NonWorking;
                label = "Clinic closed";
                detail = "Sunday";
            }
            else if (leave is not null)
            {
                kind = UnavailableBlockKind.Leave;
                label = "On leave";
                detail = leave.Reason;
            }
            else
            {
                kind = UnavailableBlockKind.NonWorking;
                label = "Not working";
                detail = $"Off on {date.DayOfWeek}s";
            }

            return
            [
                CreateUnavailableBlock(kind, ClinicOpen, ClinicClose, label, detail)
            ];
        }

        var blocks = new List<CalendarUnavailableBlock>();
        var workStart = plan.ScheduleStart ?? ClinicOpen;
        var workEnd = plan.ScheduleEnd ?? ClinicClose;

        if (workStart > ClinicOpen)
        {
            blocks.Add(CreateUnavailableBlock(
                UnavailableBlockKind.NonWorking,
                ClinicOpen,
                workStart,
                "Non-working hours",
                $"Starts at {workStart:HH:mm}"));
        }

        if (plan.BreakStart.HasValue && plan.BreakEnd.HasValue)
        {
            blocks.Add(CreateUnavailableBlock(
                UnavailableBlockKind.Break,
                plan.BreakStart.Value,
                plan.BreakEnd.Value,
                "Break",
                $"{plan.BreakStart.Value:HH:mm} – {plan.BreakEnd.Value:HH:mm}"));
        }

        if (workEnd < ClinicClose)
        {
            blocks.Add(CreateUnavailableBlock(
                UnavailableBlockKind.NonWorking,
                workEnd,
                ClinicClose,
                "Non-working hours",
                $"Ends at {workEnd:HH:mm}"));
        }

        return blocks;
    }

    private CalendarColumn BuildColumn(
        DateOnly date,
        Doctor doctor,
        string headerTitle,
        string? headerSubtitle,
        DateOnly today,
        DateTime now,
        Dictionary<DateOnly, ClinicHoliday> holidaysByDate,
        Dictionary<int, List<DoctorLeave>> leavesByDoctor,
        Dictionary<int, IReadOnlyList<DoctorSchedule>> schedulesByDoctor,
        Dictionary<(int DoctorId, DateOnly Date), List<Appointment>> appointmentsByDoctorAndDate,
        Dictionary<(int DoctorId, DateOnly Date), List<GroupSession>> sessionsByDoctorAndDate)
    {
        holidaysByDate.TryGetValue(date, out var holiday);

        DoctorLeave? leave = null;
        if (leavesByDoctor.TryGetValue(doctor.Id, out var doctorLeaves))
        {
            leave = doctorLeaves.FirstOrDefault(l => l.StartDate <= date && l.EndDate >= date);
        }

        var doctorSchedules = schedulesByDoctor.TryGetValue(doctor.Id, out var scheds)
            ? scheds
            : [];

        var plan = ScheduleService.EvaluateDayAvailabilityPlan(
            doctor.FullName,
            date,
            holiday,
            leave,
            doctorSchedules);

        var unavailableBlocks = BuildUnavailableBlocks(date, plan, holiday, leave);

        var rawAppointments = appointmentsByDoctorAndDate.TryGetValue((doctor.Id, date), out var list)
            ? list
            : [];

        var appointmentItems = rawAppointments
            .Select(ToAppointmentItem)
            .ToList();

        var rawSessions = sessionsByDoctorAndDate.TryGetValue((doctor.Id, date), out var sessList)
            ? sessList
            : [];

        var sessionItems = rawSessions
            .Select(ToGroupSessionItem)
            .ToList();

        var emptySlots = BuildEmptySlots(date, doctor.Id, unavailableBlocks, appointmentItems, sessionItems, now);
        var agendaItems = BuildAgendaItems(unavailableBlocks, appointmentItems, sessionItems, emptySlots);

        return new CalendarColumn(
            Date: date,
            DoctorId: doctor.Id,
            DoctorName: doctor.FullName,
            DoctorSpecialization: doctor.Specialization,
            HeaderTitle: headerTitle,
            HeaderSubtitle: headerSubtitle,
            IsToday: date == today,
            IsClosedDay: !plan.IsAvailable,
            Appointments: appointmentItems,
            UnavailableBlocks: unavailableBlocks,
            EmptySlots: emptySlots,
            AgendaItems: agendaItems,
            GroupSessions: sessionItems);
    }

    private List<CalendarEmptySlot> BuildEmptySlots(
        DateOnly date,
        int doctorId,
        IReadOnlyList<CalendarUnavailableBlock> unavailableBlocks,
        IReadOnlyList<CalendarAppointmentItem> appointments,
        IReadOnlyList<CalendarGroupSessionItem> sessions,
        DateTime now)
    {
        // Minimum duration from AvailabilityService / clinic rules keeps slot checks consistent.
        var slotStep = TimeSpan.FromMinutes(GridSlotMinutes);
        var minBookingDuration = TimeSpan.FromMinutes(
            Math.Max(ClinicValidationService.MinDurationMinutes, availabilityService.SlotIntervalMinutes));
        var clinicCloseDt = date.ToDateTime(ClinicClose);
        var slots = new List<CalendarEmptySlot>();

        for (var rowIndex = 0; rowIndex < TotalGridRows; rowIndex++)
        {
            var slotStartTime = ClinicOpen.AddMinutes(rowIndex * GridSlotMinutes);
            var slotEndTime = slotStartTime.AddMinutes(GridSlotMinutes);
            var slotStartDt = date.ToDateTime(slotStartTime);
            var slotEndDt = date.ToDateTime(slotEndTime);

            var overlapsUnavailable = unavailableBlocks.Any(b =>
                AvailabilityService.Overlaps(
                    slotStartDt,
                    slotEndDt,
                    date.ToDateTime(b.StartTime),
                    date.ToDateTime(b.EndTime)));
            if (overlapsUnavailable)
            {
                continue;
            }

            // Use AvailabilityService.Overlaps rather than duplicating interval overlap checks.
            var overlapsRenderedAppointment = appointments.Any(a =>
                AvailabilityService.Overlaps(slotStartDt, slotEndDt, a.StartTime, a.EndTime));
            if (overlapsRenderedAppointment)
            {
                continue;
            }

            var overlapsGroupSession = sessions.Any(s =>
                AvailabilityService.Overlaps(slotStartDt, slotEndDt, s.StartTime, s.EndTime));
            if (overlapsGroupSession)
            {
                continue;
            }

            var isFuture = slotStartDt > now;
            var hasRoomBeforeClose = slotStartDt.Add(minBookingDuration) <= clinicCloseDt || slotStartDt.Add(slotStep) <= clinicCloseDt;
            var isBookable = isFuture && hasRoomBeforeClose;

            slots.Add(new CalendarEmptySlot(
                Date: date,
                DoctorId: doctorId,
                StartTime: slotStartTime,
                EndTime: slotEndTime,
                StartRow: rowIndex + 1,
                RowSpan: 1,
                IsBookable: isBookable));
        }

        return slots;
    }

    private static List<CalendarAgendaItem> BuildAgendaItems(
        IReadOnlyList<CalendarUnavailableBlock> unavailableBlocks,
        IReadOnlyList<CalendarAppointmentItem> appointments,
        IReadOnlyList<CalendarGroupSessionItem> sessions,
        IReadOnlyList<CalendarEmptySlot> emptySlots)
    {
        var items = new List<CalendarAgendaItem>();

        foreach (var block in unavailableBlocks)
        {
            items.Add(new CalendarAgendaItem(
                CalendarAgendaItemKind.Unavailable,
                block.StartTime,
                block.EndTime,
                Unavailable: block));
        }

        foreach (var appt in appointments)
        {
            items.Add(new CalendarAgendaItem(
                CalendarAgendaItemKind.Appointment,
                TimeOnly.FromDateTime(appt.StartTime),
                TimeOnly.FromDateTime(appt.EndTime),
                Appointment: appt));
        }

        foreach (var session in sessions)
        {
            items.Add(new CalendarAgendaItem(
                CalendarAgendaItemKind.GroupSession,
                TimeOnly.FromDateTime(session.StartTime),
                TimeOnly.FromDateTime(session.EndTime),
                GroupSession: session));
        }

        // Collapse contiguous bookable empty slots into readable open windows for mobile agenda view.
        CalendarEmptySlot? runStart = null;
        CalendarEmptySlot? runEnd = null;
        foreach (var slot in emptySlots.Where(s => s.IsBookable).OrderBy(s => s.StartTime))
        {
            if (runStart is null)
            {
                runStart = slot;
                runEnd = slot;
            }
            else if (runEnd is not null && slot.StartTime == runEnd.EndTime)
            {
                runEnd = slot;
            }
            else
            {
                items.Add(new CalendarAgendaItem(
                    CalendarAgendaItemKind.OpenSlot,
                    runStart.StartTime,
                    runEnd!.EndTime,
                    IsBookable: true));
                runStart = slot;
                runEnd = slot;
            }
        }

        if (runStart is not null && runEnd is not null)
        {
            items.Add(new CalendarAgendaItem(
                CalendarAgendaItemKind.OpenSlot,
                runStart.StartTime,
                runEnd.EndTime,
                IsBookable: true));
        }

        return items
            .OrderBy(i => i.StartTime)
            .ThenBy(i => i.Kind == CalendarAgendaItemKind.Unavailable ? 0 : i.Kind == CalendarAgendaItemKind.Appointment ? 1 : 2)
            .ToList();
    }

    private static CalendarGroupSessionItem ToGroupSessionItem(GroupSession session)
    {
        var (startRow, rowSpan) = ToGridRange(
            TimeOnly.FromDateTime(session.StartTime),
            TimeOnly.FromDateTime(session.EndTime));

        var bookedCount = session.Appointments.Count(a => a.Status != AppointmentStatus.Cancelled);
        var serviceName = session.ClinicService?.Name ?? "Group Session";

        return new CalendarGroupSessionItem(
            Id: session.Id,
            DoctorId: session.DoctorId,
            ServiceName: serviceName,
            StartTime: session.StartTime,
            EndTime: session.EndTime,
            BookedCount: bookedCount,
            Capacity: session.Capacity,
            IsCancelled: session.IsCancelled,
            StartRow: startRow,
            RowSpan: rowSpan,
            IsCompact: rowSpan <= 1);
    }

    private static CalendarAppointmentItem ToAppointmentItem(Appointment appt)
    {
        var (startRow, rowSpan) = ToGridRange(
            TimeOnly.FromDateTime(appt.StartTime),
            TimeOnly.FromDateTime(appt.EndTime));

        var patientName = appt.Patient is null
            ? $"Patient #{appt.PatientId}"
            : $"{appt.Patient.FirstName} {appt.Patient.LastName}";
        var serviceName = appt.ClinicService?.Name ?? "Custom visit";

        return new CalendarAppointmentItem(
            Id: appt.Id,
            BookingReference: appt.BookingReference,
            DoctorId: appt.DoctorId,
            PatientName: patientName,
            ServiceName: serviceName,
            Reason: appt.Reason,
            StartTime: appt.StartTime,
            EndTime: appt.EndTime,
            Status: appt.Status,
            StartRow: startRow,
            RowSpan: rowSpan,
            IsCompact: rowSpan <= 1);
    }

    private static CalendarUnavailableBlock CreateUnavailableBlock(
        UnavailableBlockKind kind,
        TimeOnly start,
        TimeOnly end,
        string label,
        string? detail)
    {
        var (startRow, rowSpan) = ToGridRange(start, end);
        return new CalendarUnavailableBlock(kind, start, end, label, detail, startRow, rowSpan);
    }

    private static (int StartRow, int RowSpan) ToGridRange(TimeOnly start, TimeOnly end)
    {
        var clampedStart = start < ClinicOpen ? ClinicOpen : start;
        var clampedEnd = end > ClinicClose ? ClinicClose : end;
        if (clampedEnd <= clampedStart)
        {
            clampedEnd = clampedStart.AddMinutes(GridSlotMinutes);
        }

        var startMinutes = (clampedStart - ClinicOpen).TotalMinutes;
        var endMinutes = (clampedEnd - ClinicOpen).TotalMinutes;

        var startRow = Math.Clamp((int)Math.Floor(startMinutes / GridSlotMinutes) + 1, 1, TotalGridRows);
        var endRowExclusive = Math.Clamp((int)Math.Ceiling(endMinutes / GridSlotMinutes) + 1, startRow + 1, TotalGridRows + 1);
        return (startRow, endRowExclusive - startRow);
    }

    private static List<CalendarTimeLabel> BuildTimeLabels()
    {
        var labels = new List<CalendarTimeLabel>();
        for (var row = 0; row < TotalGridRows; row += 2)
        {
            var time = ClinicOpen.AddMinutes(row * GridSlotMinutes);
            labels.Add(new CalendarTimeLabel(time, row + 1, time.Minute == 0));
        }

        return labels;
    }
}
