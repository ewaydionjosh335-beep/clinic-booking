using System.Security.Claims;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Tests;

public class CalendarTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _timeProvider;
    private readonly ClinicClock _clock;
    private readonly ScheduleService _scheduleService;
    private readonly AvailabilityService _availabilityService;
    private readonly CalendarService _calendarService;
    private readonly AppointmentService _appointmentService;

    // 2026-12-07 08:00 Asia/Manila (00:00 UTC), Monday.
    private static readonly DateTimeOffset DefaultUtcNow = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly TestMonday = new(2026, 12, 14);

    public CalendarTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _timeProvider = new FakeTimeProvider(DefaultUtcNow);
        _clock = ClinicClock.Create(_timeProvider);
        _scheduleService = new ScheduleService(_db, _clock);
        _availabilityService = new AvailabilityService(_db, _clock, _scheduleService);
        _calendarService = new CalendarService(_db, _clock, _availabilityService);
        _appointmentService = new AppointmentService(
            _db,
            _availabilityService,
            new NullEmailService(),
            _clock,
            NullLogger<AppointmentService>.Instance);
    }

    [Fact]
    public async Task DayView_LoadsOnlySelectedDate_AndOnlyActiveDoctors()
    {
        var inactiveDoctor = new Doctor
        {
            FullName = "Dr. Inactive Test",
            Specialization = "Cardiology",
            Email = "inactive@clinic.example",
            IsActive = false
        };
        _db.Doctors.Add(inactiveDoctor);
        await _db.SaveChangesAsync();

        var targetDay = TestMonday;
        _db.Appointments.AddRange(
            MakeDirectAppointment(1, 1, targetDay.AddDays(-1), 9, 0, 9, 30, AppointmentStatus.Confirmed, "Prior day"),
            MakeDirectAppointment(1, 1, targetDay, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Target morning"),
            MakeDirectAppointment(2, 2, targetDay, 10, 0, 10, 30, AppointmentStatus.Pending, "Target doctor 2"),
            MakeDirectAppointment(3, 1, targetDay.AddDays(1), 11, 0, 11, 30, AppointmentStatus.Confirmed, "Next day"),
            MakeDirectAppointment(4, inactiveDoctor.Id, targetDay, 14, 0, 14, 30, AppointmentStatus.Confirmed, "Inactive doctor"));
        await _db.SaveChangesAsync();

        var data = await _calendarService.GetCalendarAsync(CalendarViewMode.Day, date: targetDay);

        Assert.Equal(CalendarViewMode.Day, data.Mode);
        Assert.Equal(targetDay, data.RangeStart);
        Assert.Equal(targetDay, data.RangeEnd);
        Assert.Equal(targetDay.AddDays(-1), data.PreviousDate);
        Assert.Equal(targetDay.AddDays(1), data.NextDate);

        // Only the 3 active seeded doctors appear.
        Assert.Equal(3, data.Columns.Count);
        Assert.DoesNotContain(data.Columns, c => c.DoctorId == inactiveDoctor.Id);

        var loadedReasons = data.Columns
            .SelectMany(c => c.Appointments)
            .Select(a => a.Reason)
            .ToList();

        Assert.Equal(2, loadedReasons.Count);
        Assert.Contains("Target morning", loadedReasons);
        Assert.Contains("Target doctor 2", loadedReasons);
        Assert.DoesNotContain("Prior day", loadedReasons);
        Assert.DoesNotContain("Next day", loadedReasons);
        Assert.DoesNotContain("Inactive doctor", loadedReasons);
    }

    [Fact]
    public async Task WeekView_LoadsOnlyMondayToSundayRange_ForSelectedDoctor()
    {
        var wednesday = TestMonday.AddDays(2); // 2026-12-16
        var sundayBefore = TestMonday.AddDays(-1);
        var saturdayInWeek = TestMonday.AddDays(5);
        var mondayAfter = TestMonday.AddDays(7);

        _db.Appointments.AddRange(
            MakeDirectAppointment(1, 1, sundayBefore, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Previous week"),
            MakeDirectAppointment(1, 1, TestMonday, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Monday visit"),
            MakeDirectAppointment(2, 1, saturdayInWeek, 14, 0, 14, 30, AppointmentStatus.Completed, "Saturday visit"),
            MakeDirectAppointment(3, 1, mondayAfter, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Next week"),
            MakeDirectAppointment(4, 2, wednesday, 10, 0, 10, 30, AppointmentStatus.Confirmed, "Other doctor"));
        await _db.SaveChangesAsync();

        var data = await _calendarService.GetCalendarAsync(CalendarViewMode.Week, date: wednesday, doctorId: 1);

        Assert.Equal(CalendarViewMode.Week, data.Mode);
        Assert.Equal(TestMonday, data.RangeStart);
        Assert.Equal(TestMonday.AddDays(6), data.RangeEnd);
        Assert.Equal(TestMonday.AddDays(-7), data.PreviousDate);
        Assert.Equal(TestMonday.AddDays(7), data.NextDate);
        Assert.Equal(7, data.Columns.Count);
        Assert.All(data.Columns, c => Assert.Equal(1, c.DoctorId));

        var loadedReasons = data.Columns
            .SelectMany(c => c.Appointments)
            .Select(a => a.Reason)
            .ToList();

        Assert.Equal(2, loadedReasons.Count);
        Assert.Contains("Monday visit", loadedReasons);
        Assert.Contains("Saturday visit", loadedReasons);
        Assert.DoesNotContain("Previous week", loadedReasons);
        Assert.DoesNotContain("Next week", loadedReasons);
        Assert.DoesNotContain("Other doctor", loadedReasons);
    }

    [Fact]
    public async Task DefaultDate_UsesClinicClockManilaTodayAcrossUtcMidnight()
    {
        // 2026-12-14 16:30 UTC == 2026-12-15 00:30 Asia/Manila
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 16, 30, 0, TimeSpan.Zero));

        var data = await _calendarService.GetCalendarAsync(CalendarViewMode.Day);

        Assert.Equal(new DateOnly(2026, 12, 15), data.Today);
        Assert.Equal(new DateOnly(2026, 12, 15), data.SelectedDate);
    }

    [Fact]
    public async Task CancelledAppointments_ExcludedByDefault_LeaveSlotBookable()
    {
        _db.Appointments.Add(MakeDirectAppointment(
            1, 1, TestMonday, 9, 0, 9, 30, AppointmentStatus.Cancelled, "Cancelled visit"));
        await _db.SaveChangesAsync();

        var defaultView = await _calendarService.GetCalendarAsync(CalendarViewMode.Day, date: TestMonday);
        var doc1Default = defaultView.Columns.Single(c => c.DoctorId == 1);

        Assert.Empty(doc1Default.Appointments);
        Assert.Contains(doc1Default.EmptySlots, s => s.StartTime == new TimeOnly(9, 0) && s.IsBookable);
        Assert.Contains(doc1Default.EmptySlots, s => s.StartTime == new TimeOnly(9, 15) && s.IsBookable);

        var withCancelled = await _calendarService.GetCalendarAsync(
            CalendarViewMode.Day,
            date: TestMonday,
            includeCancelled: true);
        var doc1WithCancelled = withCancelled.Columns.Single(c => c.DoctorId == 1);

        var appt = Assert.Single(doc1WithCancelled.Appointments);
        Assert.Equal(AppointmentStatus.Cancelled, appt.Status);
    }

    [Fact]
    public async Task UnavailableBlocks_ShowNonWorkingHoursAndBreak_AndExcludeThemFromEmptySlots()
    {
        var days = ScheduleService.ClinicDays.Select(day => new DoctorDayScheduleInput(
            day,
            IsWorkingDay: true,
            StartTime: new TimeOnly(9, 0),
            EndTime: new TimeOnly(16, 0),
            BreakStartTime: new TimeOnly(12, 0),
            BreakEndTime: new TimeOnly(13, 0))).ToList();

        var saved = await _scheduleService.SaveDoctorScheduleAsync(1, days);
        Assert.True(saved.Success);

        var data = await _calendarService.GetCalendarAsync(CalendarViewMode.Day, date: TestMonday);
        var col = data.Columns.Single(c => c.DoctorId == 1);

        Assert.False(col.IsClosedDay);
        Assert.Equal(3, col.UnavailableBlocks.Count);

        var morningOff = col.UnavailableBlocks[0];
        Assert.Equal(UnavailableBlockKind.NonWorking, morningOff.Kind);
        Assert.Equal(new TimeOnly(8, 0), morningOff.StartTime);
        Assert.Equal(new TimeOnly(9, 0), morningOff.EndTime);
        Assert.Equal(1, morningOff.StartRow);
        Assert.Equal(4, morningOff.RowSpan);

        var lunchBreak = col.UnavailableBlocks[1];
        Assert.Equal(UnavailableBlockKind.Break, lunchBreak.Kind);
        Assert.Equal(new TimeOnly(12, 0), lunchBreak.StartTime);
        Assert.Equal(new TimeOnly(13, 0), lunchBreak.EndTime);
        Assert.Equal(17, lunchBreak.StartRow);
        Assert.Equal(4, lunchBreak.RowSpan);

        var eveningOff = col.UnavailableBlocks[2];
        Assert.Equal(UnavailableBlockKind.NonWorking, eveningOff.Kind);
        Assert.Equal(new TimeOnly(16, 0), eveningOff.StartTime);
        Assert.Equal(new TimeOnly(17, 0), eveningOff.EndTime);
        Assert.Equal(33, eveningOff.StartRow);
        Assert.Equal(4, eveningOff.RowSpan);

        // No empty slot overlaps any unavailable block.
        Assert.DoesNotContain(col.EmptySlots, s => s.StartTime < new TimeOnly(9, 0));
        Assert.DoesNotContain(col.EmptySlots, s => s.StartTime >= new TimeOnly(12, 0) && s.StartTime < new TimeOnly(13, 0));
        Assert.DoesNotContain(col.EmptySlots, s => s.StartTime >= new TimeOnly(16, 0));
        Assert.Contains(col.EmptySlots, s => s.StartTime == new TimeOnly(9, 0) && s.IsBookable);
        Assert.Contains(col.EmptySlots, s => s.StartTime == new TimeOnly(13, 0) && s.IsBookable);
    }

    [Fact]
    public async Task UnavailableBlocks_DoctorLeave_BlocksFullDayOnlyForDoctorOnLeave()
    {
        var leaveResult = await _scheduleService.AddDoctorLeaveAsync(2, TestMonday, TestMonday.AddDays(1), "Medical conference");
        Assert.True(leaveResult.Success);

        var data = await _calendarService.GetCalendarAsync(CalendarViewMode.Day, date: TestMonday);
        var doc2 = data.Columns.Single(c => c.DoctorId == 2);
        var doc1 = data.Columns.Single(c => c.DoctorId == 1);

        Assert.True(doc2.IsClosedDay);
        var block = Assert.Single(doc2.UnavailableBlocks);
        Assert.Equal(UnavailableBlockKind.Leave, block.Kind);
        Assert.Equal(new TimeOnly(8, 0), block.StartTime);
        Assert.Equal(new TimeOnly(17, 0), block.EndTime);
        Assert.Equal(1, block.StartRow);
        Assert.Equal(36, block.RowSpan);
        Assert.Equal("Medical conference", block.Detail);
        Assert.Empty(doc2.EmptySlots);

        Assert.False(doc1.IsClosedDay);
        Assert.NotEmpty(doc1.EmptySlots);
    }

    [Fact]
    public async Task UnavailableBlocks_ClinicHoliday_BlocksAllDoctorsAndTakesPrecedenceOverLeave()
    {
        Assert.True((await _scheduleService.AddDoctorLeaveAsync(2, TestMonday, TestMonday, "Conference")).Success);
        Assert.True((await _scheduleService.AddClinicHolidayAsync(TestMonday, "Clinic Foundation Day")).Success);

        var data = await _calendarService.GetCalendarAsync(CalendarViewMode.Day, date: TestMonday);

        Assert.All(data.Columns, col =>
        {
            Assert.True(col.IsClosedDay);
            var block = Assert.Single(col.UnavailableBlocks);
            Assert.Equal(UnavailableBlockKind.Holiday, block.Kind);
            Assert.Equal("Clinic Foundation Day", block.Detail);
            Assert.Equal(36, block.RowSpan);
            Assert.Empty(col.EmptySlots);
        });
    }

    [Fact]
    public async Task UnavailableBlocks_SundayAndNonWorkingWeekday_ProduceNonWorkingBlocks()
    {
        var sunday = TestMonday.AddDays(6); // 2026-12-20
        var sundayData = await _calendarService.GetCalendarAsync(CalendarViewMode.Day, date: sunday);
        Assert.All(sundayData.Columns, col =>
        {
            Assert.True(col.IsClosedDay);
            var block = Assert.Single(col.UnavailableBlocks);
            Assert.Equal(UnavailableBlockKind.NonWorking, block.Kind);
            Assert.Equal("Clinic closed", block.Label);
            Assert.Empty(col.EmptySlots);
        });

        var wednesdayOff = ScheduleService.ClinicDays.Select(day => new DoctorDayScheduleInput(
            day,
            IsWorkingDay: day != DayOfWeek.Wednesday,
            StartTime: new TimeOnly(8, 0),
            EndTime: new TimeOnly(17, 0),
            BreakStartTime: null,
            BreakEndTime: null)).ToList();
        Assert.True((await _scheduleService.SaveDoctorScheduleAsync(3, wednesdayOff)).Success);

        var wednesdayData = await _calendarService.GetCalendarAsync(CalendarViewMode.Day, date: TestMonday.AddDays(2));
        var doc3 = wednesdayData.Columns.Single(c => c.DoctorId == 3);
        Assert.True(doc3.IsClosedDay);
        var wedBlock = Assert.Single(doc3.UnavailableBlocks);
        Assert.Equal(UnavailableBlockKind.NonWorking, wedBlock.Kind);
        Assert.Equal("Not working", wedBlock.Label);
        Assert.Empty(doc3.EmptySlots);
    }

    [Fact]
    public async Task EmptySlotsAndAgenda_ExcludeOverlappingAppointments_AndMarkPastSlotsUnbookable()
    {
        // Set clinic clock to 2026-12-14 10:10 Asia/Manila (02:10 UTC).
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 2, 10, 0, TimeSpan.Zero));

        _db.Appointments.Add(MakeDirectAppointment(
            1, 1, TestMonday, 11, 0, 11, 45, AppointmentStatus.Confirmed, "45-min exam", serviceId: 3));
        await _db.SaveChangesAsync();

        var data = await _calendarService.GetCalendarAsync(CalendarViewMode.Day, date: TestMonday, doctorId: 1);
        var doc1 = data.Columns.Single(c => c.DoctorId == 1);

        // Past slots (<= 10:10) exist on the grid but are not bookable.
        var slot1000 = Assert.Single(doc1.EmptySlots, s => s.StartTime == new TimeOnly(10, 0));
        Assert.False(slot1000.IsBookable);

        // Future slot (10:15) is bookable.
        var slot1015 = Assert.Single(doc1.EmptySlots, s => s.StartTime == new TimeOnly(10, 15));
        Assert.True(slot1015.IsBookable);

        // Appointment slots 11:00, 11:15, 11:30 are excluded from EmptySlots.
        Assert.DoesNotContain(doc1.EmptySlots, s => s.StartTime >= new TimeOnly(11, 0) && s.StartTime < new TimeOnly(11, 45));
        Assert.Contains(doc1.EmptySlots, s => s.StartTime == new TimeOnly(11, 45) && s.IsBookable);

        // Mobile agenda collapses contiguous bookable windows cleanly around the appointment.
        var openWindows = doc1.AgendaItems.Where(i => i.Kind == CalendarAgendaItemKind.OpenSlot).ToList();
        Assert.Equal(2, openWindows.Count);
        Assert.Equal(new TimeOnly(10, 15), openWindows[0].StartTime);
        Assert.Equal(new TimeOnly(11, 0), openWindows[0].EndTime);
        Assert.Equal(new TimeOnly(11, 45), openWindows[1].StartTime);
        Assert.Equal(new TimeOnly(17, 0), openWindows[1].EndTime);

        var agendaAppt = Assert.Single(doc1.AgendaItems, i => i.Kind == CalendarAgendaItemKind.Appointment);
        Assert.Equal("Liam Carter", agendaAppt.Appointment!.PatientName);
        Assert.Equal("Physical Examination", agendaAppt.Appointment.ServiceName);
    }

    [Fact]
    public async Task AppointmentsCreate_PrefillsDoctorDateAndTime_ForStaffAndClampsNearClose()
    {
        var staffPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "staff-1"),
            new Claim(ClaimTypes.Name, "staff@clinic.example"),
            new Claim(ClaimTypes.Role, Roles.Staff)
        ], "TestAuth"));

        var createModel = new Pages.Appointments.CreateModel(
            _appointmentService,
            _availabilityService,
            new PatientService(_db, _clock),
            new DoctorService(_db),
            new ClinicServiceCatalog(_db),
            _clock)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext { User = staffPrincipal }
            }
        };

        var result = await createModel.OnGetAsync(doctorId: 2, date: TestMonday, time: "14:15");
        Assert.IsType<PageResult>(result);
        Assert.Equal(2, createModel.Appointment.DoctorId);
        Assert.Equal(TestMonday.ToDateTime(new TimeOnly(14, 15)), createModel.Appointment.StartTime);
        Assert.Equal(TestMonday.ToDateTime(new TimeOnly(14, 45)), createModel.Appointment.EndTime);

        // Clicking 16:45 clamps default 30-min duration to 17:00 clinic close (15 min).
        var nearCloseResult = await createModel.OnGetAsync(doctorId: 1, date: TestMonday, time: "16:45");
        Assert.IsType<PageResult>(nearCloseResult);
        Assert.Equal(1, createModel.Appointment.DoctorId);
        Assert.Equal(TestMonday.ToDateTime(new TimeOnly(16, 45)), createModel.Appointment.StartTime);
        Assert.Equal(TestMonday.ToDateTime(new TimeOnly(17, 0)), createModel.Appointment.EndTime);
    }

    private Appointment MakeDirectAppointment(
        int patientId,
        int doctorId,
        DateOnly date,
        int startH,
        int startM,
        int endH,
        int endM,
        AppointmentStatus status,
        string reason,
        int? serviceId = 1) =>
        new()
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = patientId,
            DoctorId = doctorId,
            ClinicServiceId = serviceId,
            StartTime = date.ToDateTime(new TimeOnly(startH, startM)),
            EndTime = date.ToDateTime(new TimeOnly(endH, endM)),
            Reason = reason,
            Status = status,
            CreatedAt = _clock.UtcNow
        };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class NullEmailService : IEmailService
    {
        public Task SendAsync(
            string toEmail,
            string toName,
            string subject,
            string body,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
