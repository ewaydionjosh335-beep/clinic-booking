using System.Security.Claims;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Tests;

public class ScheduleTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _fakeTime;
    private readonly ClinicClock _clock;
    private readonly DoctorService _doctorService;
    private readonly ScheduleService _scheduleService;
    private readonly AvailabilityService _availability;
    private readonly AppointmentService _appointments;

    // Monday 2026-12-07 08:00 Asia/Manila (00:00 UTC)
    private static readonly DateOnly FutureMonday = new(2026, 12, 14);
    private static readonly DateOnly FutureSaturday = new(2026, 12, 19);

    public ScheduleTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero));
        _clock = ClinicClock.Create(_fakeTime);
        _doctorService = new DoctorService(_db);
        _scheduleService = new ScheduleService(_db, _clock);
        _availability = new AvailabilityService(_db, _clock, _scheduleService);
        _appointments = new AppointmentService(
            _db,
            _availability,
            new NoOpEmailService(),
            _clock,
            NullLogger<AppointmentService>.Instance);
    }

    [Fact]
    public async Task SaveDoctorScheduleAsync_RejectsOutsideClinicHoursSundayAndInvalidBreaks()
    {
        var sundayWorking = MakeStandardWeek();
        sundayWorking.Add(new DoctorDayScheduleInput(DayOfWeek.Sunday, true, new TimeOnly(9, 0), new TimeOnly(12, 0), null, null));
        var sundayRes = await _scheduleService.SaveDoctorScheduleAsync(1, sundayWorking);
        Assert.False(sundayRes.Success);
        Assert.Contains("closed on Sundays", sundayRes.Error);

        var outsideHours = MakeStandardWeek();
        outsideHours[0] = new DoctorDayScheduleInput(DayOfWeek.Monday, true, new TimeOnly(7, 30), new TimeOnly(17, 0), null, null);
        var outsideRes = await _scheduleService.SaveDoctorScheduleAsync(1, outsideHours);
        Assert.False(outsideRes.Success);
        Assert.Contains("inside clinic hours", outsideRes.Error);

        var halfBreak = MakeStandardWeek();
        halfBreak[0] = new DoctorDayScheduleInput(DayOfWeek.Monday, true, new TimeOnly(8, 0), new TimeOnly(17, 0), new TimeOnly(12, 0), null);
        var halfBreakRes = await _scheduleService.SaveDoctorScheduleAsync(1, halfBreak);
        Assert.False(halfBreakRes.Success);
        Assert.Contains("both break start and break end", halfBreakRes.Error);

        var breakTouchesEdge = MakeStandardWeek();
        breakTouchesEdge[0] = new DoctorDayScheduleInput(DayOfWeek.Monday, true, new TimeOnly(9, 0), new TimeOnly(17, 0), new TimeOnly(9, 0), new TimeOnly(10, 0));
        var edgeBreakRes = await _scheduleService.SaveDoctorScheduleAsync(1, breakTouchesEdge);
        Assert.False(edgeBreakRes.Success);
        Assert.Contains("strictly inside working hours", edgeBreakRes.Error);
    }

    [Fact]
    public async Task SaveDoctorScheduleAsync_WarnsAboutAffectedAppointments_NeverCancelsSilently_AndEnforcesNewHoursAndBreaks()
    {
        // Seed future scheduled appointments before tightening Doctor 1's schedule.
        var earlyAppt = MakeAppointment(patientId: 1, doctorId: 1, FutureMonday, 8, 15, 8, 45, "Early visit");
        var breakAppt = MakeAppointment(patientId: 2, doctorId: 1, FutureMonday, 12, 15, 12, 45, "Lunchtime visit");
        var okAppt = MakeAppointment(patientId: 3, doctorId: 1, FutureMonday, 10, 0, 10, 30, "Mid-morning visit");
        var satAppt = MakeAppointment(patientId: 4, doctorId: 1, FutureSaturday, 9, 0, 9, 30, "Saturday visit");
        var cancelledAppt = MakeAppointment(patientId: 5, doctorId: 1, FutureMonday.AddDays(1), 12, 15, 12, 45, "Cancelled break visit");

        foreach (var a in new[] { earlyAppt, breakAppt, okAppt, satAppt, cancelledAppt })
        {
            Assert.True((await _appointments.CreateAsync(a)).Success);
        }
        Assert.True((await _appointments.CancelAsync(cancelledAppt.Id)).Success);

        // Save schedule: Mon-Fri 09:00-16:00 with 12:00-13:00 break, Saturday off.
        var days = ScheduleService.ClinicDays.Select(d =>
            d == DayOfWeek.Saturday
                ? new DoctorDayScheduleInput(d, false, new TimeOnly(8, 0), new TimeOnly(17, 0), null, null)
                : new DoctorDayScheduleInput(d, true, new TimeOnly(9, 0), new TimeOnly(16, 0), new TimeOnly(12, 0), new TimeOnly(13, 0)))
            .ToList();

        var saveResult = await _scheduleService.SaveDoctorScheduleAsync(1, days);

        Assert.True(saveResult.Success);
        Assert.Equal(3, saveResult.Affected.Count);
        Assert.Contains(saveResult.Affected, a => a.AppointmentId == earlyAppt.Id && a.ConflictReason.Contains("Outside working hours"));
        Assert.Contains(saveResult.Affected, a => a.AppointmentId == breakAppt.Id && a.ConflictReason.Contains("Overlaps break"));
        Assert.Contains(saveResult.Affected, a => a.AppointmentId == satAppt.Id && a.ConflictReason.Contains("Saturday"));
        Assert.DoesNotContain(saveResult.Affected, a => a.AppointmentId == okAppt.Id);
        Assert.DoesNotContain(saveResult.Affected, a => a.AppointmentId == cancelledAppt.Id);

        // Crucial: NO affected appointment was cancelled silently.
        foreach (var id in new[] { earlyAppt.Id, breakAppt.Id, satAppt.Id, okAppt.Id })
        {
            var reloaded = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);
            Assert.Equal(AppointmentStatus.Confirmed, reloaded.Status);
        }

        // Availability on Monday splits cleanly around working hours, 10:00-10:30 booking, and 12:00-13:00 break.
        // Note: earlyAppt (08:15-08:45) is before 09:00 open and breakAppt (12:15-12:45) is inside break.
        var mondaySlots = await _availability.GetAvailableSlotsAsync(1, FutureMonday);
        Assert.Equal(3, mondaySlots.Count);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(9, 0)), mondaySlots[0].Start);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(10, 0)), mondaySlots[0].End);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(10, 30)), mondaySlots[1].Start);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(12, 0)), mondaySlots[1].End);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(13, 0)), mondaySlots[2].Start);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(16, 0)), mondaySlots[2].End);

        // Saturday is a day off -> no available slots.
        Assert.Empty(await _availability.GetAvailableSlotsAsync(1, FutureSaturday));

        // New bookings outside schedule, during break, or on day off are blocked.
        var duringBreak = await _appointments.CreateAsync(MakeAppointment(5, 1, FutureMonday.AddDays(1), 12, 0, 12, 30, "Break test"));
        Assert.False(duringBreak.Success);
        Assert.Contains("break", duringBreak.Error, StringComparison.OrdinalIgnoreCase);

        var beforeStart = await _appointments.CreateAsync(MakeAppointment(5, 1, FutureMonday.AddDays(1), 8, 30, 9, 0, "Early test"));
        Assert.False(beforeStart.Success);
        Assert.Contains("working hours", beforeStart.Error, StringComparison.OrdinalIgnoreCase);

        var onDayOff = await _appointments.CreateAsync(MakeAppointment(5, 1, FutureSaturday, 10, 0, 10, 30, "Off day test"));
        Assert.False(onDayOff.Success);
        Assert.Contains("not scheduled to work on Saturdays", onDayOff.Error);

        // Updating reason only on an already-affected appointment is still permitted.
        earlyAppt.Reason = "Updated note while rescheduling";
        Assert.True((await _appointments.UpdateAsync(earlyAppt)).Success);
    }

    [Fact]
    public async Task DoctorLeave_WarnsWithoutCancelling_BlocksOnlyThatDoctor_AndPreventsOverlappingLeave()
    {
        var leaveStart = new DateOnly(2026, 12, 15);
        var leaveEnd = new DateOnly(2026, 12, 16);

        var doc1Appt = MakeAppointment(1, 1, leaveStart, 10, 0, 10, 30, "Follow-up");
        var doc2Appt = MakeAppointment(2, 2, leaveStart, 10, 0, 10, 30, "Other doctor visit");
        Assert.True((await _appointments.CreateAsync(doc1Appt)).Success);
        Assert.True((await _appointments.CreateAsync(doc2Appt)).Success);

        var badRange = await _scheduleService.AddDoctorLeaveAsync(1, leaveEnd, leaveStart, "Backwards");
        Assert.False(badRange.Success);

        var addResult = await _scheduleService.AddDoctorLeaveAsync(1, leaveStart, leaveEnd, "Medical conference");
        Assert.True(addResult.Success);
        Assert.Single(addResult.Affected);
        Assert.Equal(doc1Appt.Id, addResult.Affected[0].AppointmentId);

        // Existing appointment is NOT cancelled silently.
        var reloaded = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc1Appt.Id);
        Assert.Equal(AppointmentStatus.Confirmed, reloaded.Status);

        // Overlapping leave for same doctor is rejected.
        var overlapLeave = await _scheduleService.AddDoctorLeaveAsync(1, leaveEnd, leaveEnd.AddDays(1), "Extra day");
        Assert.False(overlapLeave.Success);
        Assert.Contains("overlapping", overlapLeave.Error, StringComparison.OrdinalIgnoreCase);

        // Doctor 1 has no slots and cannot be booked during leave; Doctor 2 is still bookable.
        Assert.Empty(await _availability.GetAvailableSlotsAsync(1, leaveEnd));
        var blockedBooking = await _appointments.CreateAsync(MakeAppointment(3, 1, leaveEnd, 11, 0, 11, 30, "Blocked"));
        Assert.False(blockedBooking.Success);
        Assert.Contains("on leave", blockedBooking.Error);

        var otherDoctorBooking = await _appointments.CreateAsync(MakeAppointment(3, 2, leaveEnd, 11, 0, 11, 30, "Allowed"));
        Assert.True(otherDoctorBooking.Success);

        // Removing the leave restores Doctor 1's availability.
        var leaveId = (await _scheduleService.GetDoctorLeavesAsync(1)).Single().Id;
        var (deleted, _) = await _scheduleService.DeleteDoctorLeaveAsync(leaveId, 1);
        Assert.True(deleted);
        Assert.NotEmpty(await _availability.GetAvailableSlotsAsync(1, leaveEnd));
    }

    [Fact]
    public async Task ClinicHoliday_WarnsForAllDoctorsWithoutCancelling_BlocksBookings_AndPreventsDuplicates()
    {
        var holidayDate = new DateOnly(2026, 12, 17);

        var doc1Appt = MakeAppointment(1, 1, holidayDate, 9, 0, 9, 30, "Doc 1 visit");
        var doc2Appt = MakeAppointment(2, 2, holidayDate, 14, 0, 14, 30, "Doc 2 visit");
        Assert.True((await _appointments.CreateAsync(doc1Appt)).Success);
        Assert.True((await _appointments.CreateAsync(doc2Appt)).Success);

        var addResult = await _scheduleService.AddClinicHolidayAsync(holidayDate, "Clinic Foundation Day");
        Assert.True(addResult.Success);
        Assert.Equal(2, addResult.Affected.Count);

        // Neither appointment was cancelled silently.
        Assert.Equal(AppointmentStatus.Confirmed, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc1Appt.Id)).Status);
        Assert.Equal(AppointmentStatus.Confirmed, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc2Appt.Id)).Status);

        // Duplicate holiday date is rejected.
        var duplicate = await _scheduleService.AddClinicHolidayAsync(holidayDate, "Duplicate Holiday");
        Assert.False(duplicate.Success);
        Assert.Contains("already configured", duplicate.Error);

        // All doctors are unavailable on the holiday.
        Assert.Empty(await _availability.GetAvailableSlotsAsync(1, holidayDate));
        Assert.Empty(await _availability.GetAvailableSlotsAsync(3, holidayDate));

        var blocked = await _appointments.CreateAsync(MakeAppointment(3, 3, holidayDate, 10, 0, 10, 30, "Holiday attempt"));
        Assert.False(blocked.Success);
        Assert.Contains("Clinic Foundation Day", blocked.Error);
    }

    [Fact]
    public async Task AdminPages_SetWarningMessageWhenAppointmentsAreAffected_AndKeepThemScheduled()
    {
        var targetDate = new DateOnly(2026, 12, 18);
        var appt = MakeAppointment(1, 1, targetDate, 9, 0, 9, 30, "Friday checkup");
        Assert.True((await _appointments.CreateAsync(appt)).Success);

        var adminUser = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "admin-1"), new Claim(ClaimTypes.Role, Roles.Admin)],
            "TestAuth"));

        // 1. ScheduleModel.OnPostSaveScheduleAsync ignores unbound NewLeave validation and warns on affected appointments.
        var schedulePage = AttachContext(new Pages.Doctors.ScheduleModel(_doctorService, _scheduleService, _clock), adminUser);
        schedulePage.ModelState.AddModelError("NewLeave.Reason", "The Reason field is required.");
        schedulePage.Days = ScheduleService.ClinicDays.Select(d => new Pages.Doctors.ScheduleModel.DayScheduleInput
        {
            DayOfWeek = d,
            IsWorkingDay = d != DayOfWeek.Friday,
            StartTime = new TimeOnly(8, 0),
            EndTime = new TimeOnly(17, 0)
        }).ToList();

        var scheduleResult = await schedulePage.OnPostSaveScheduleAsync(1);
        Assert.IsType<RedirectToPageResult>(scheduleResult);
        Assert.Contains("1 upcoming scheduled appointment(s)", schedulePage.TempData["WarningMessage"]?.ToString());
        Assert.Contains("No appointments were cancelled", schedulePage.TempData["WarningMessage"]?.ToString());

        // 2. Holidays.IndexModel.OnPostAddAsync warns without cancelling.
        var holidaysPage = AttachContext(new Pages.Holidays.IndexModel(_scheduleService, _clock), adminUser);
        holidaysPage.NewHoliday = new Pages.Holidays.IndexModel.HolidayFormInput
        {
            Date = targetDate,
            Name = "Special Holiday"
        };

        var holidayResult = await holidaysPage.OnPostAddAsync();
        Assert.IsType<RedirectToPageResult>(holidayResult);
        Assert.Contains("1 upcoming scheduled appointment(s)", holidaysPage.TempData["WarningMessage"]?.ToString());

        // Appointment remains Scheduled.
        var saved = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appt.Id);
        Assert.Equal(AppointmentStatus.Confirmed, saved.Status);
    }

    private static List<DoctorDayScheduleInput> MakeStandardWeek() =>
        ScheduleService.ClinicDays
            .Select(d => new DoctorDayScheduleInput(d, true, new TimeOnly(8, 0), new TimeOnly(17, 0), null, null))
            .ToList();

    private static Appointment MakeAppointment(int patientId, int doctorId, DateOnly date, int startH, int startM, int endH, int endM, string reason) =>
        new()
        {
            PatientId = patientId,
            DoctorId = doctorId,
            StartTime = date.ToDateTime(new TimeOnly(startH, startM)),
            EndTime = date.ToDateTime(new TimeOnly(endH, endM)),
            Reason = reason
        };

    private static TPage AttachContext<TPage>(TPage page, ClaimsPrincipal user) where TPage : PageModel
    {
        var httpContext = new DefaultHttpContext { User = user };
        page.PageContext = new PageContext { HttpContext = httpContext };
        page.TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider());
        return page;
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class NoOpEmailService : IEmailService
    {
        public Task SendAsync(string toEmail, string toName, string subject, string body, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private readonly Dictionary<string, object> _store = [];
        public IDictionary<string, object> LoadTempData(HttpContext context) => _store;
        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
            _store.Clear();
            foreach (var kvp in values)
            {
                _store[kvp.Key] = kvp.Value;
            }
        }
    }
}
