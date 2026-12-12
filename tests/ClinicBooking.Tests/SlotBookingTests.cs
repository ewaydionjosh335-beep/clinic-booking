using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Tests;

public class SlotBookingTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _fakeTime;
    private readonly ClinicClock _clock;
    private readonly ClinicServiceCatalog _serviceCatalog;
    private readonly ScheduleService _scheduleService;
    private readonly AvailabilityService _availability;
    private readonly AppointmentService _appointments;

    // Monday 2026-12-07 08:10 Asia/Manila (00:10 UTC)
    private static readonly DateOnly TodayMonday = new(2026, 12, 7);
    private static readonly DateOnly NextMonday = new(2026, 12, 14);

    public SlotBookingTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 0, 10, 0, TimeSpan.Zero));
        _clock = ClinicClock.Create(_fakeTime);
        _serviceCatalog = new ClinicServiceCatalog(_db);
        _scheduleService = new ScheduleService(_db, _clock);
        _availability = new AvailabilityService(
            _db,
            _clock,
            _scheduleService,
            Options.Create(new ClinicOptions
            {
                MinimumNoticeMinutes = 120,
                BookingWindowDays = 60,
                SlotIntervalMinutes = 15
            }));
        _appointments = new AppointmentService(
            _db,
            _availability,
            new NoOpEmailService(),
            _clock,
            NullLogger<AppointmentService>.Instance);
    }

    [Fact]
    public async Task ClinicServiceCatalog_ValidatesDurationAndDuplicates_AndProtectsReferencedServices()
    {
        var tooShort = await _serviceCatalog.CreateAsync(new ClinicService { Name = "Quick", DurationMinutes = 10, IsActive = true });
        Assert.False(tooShort.Success);
        Assert.Contains("15 and 120", tooShort.Error);

        var tooLong = await _serviceCatalog.CreateAsync(new ClinicService { Name = "Long", DurationMinutes = 135, IsActive = true });
        Assert.False(tooLong.Success);

        var duplicate = await _serviceCatalog.CreateAsync(new ClinicService { Name = "general consultation", DurationMinutes = 30, IsActive = true });
        Assert.False(duplicate.Success);
        Assert.Contains("already exists", duplicate.Error);

        var created = await _serviceCatalog.CreateAsync(new ClinicService { Name = "Vaccination", DurationMinutes = 20, IsActive = true });
        Assert.True(created.Success);
        Assert.NotNull(created.Service);

        // Book an appointment using this service, then verify delete is blocked while deactivation works.
        var booked = await _appointments.BookSlotAsync(new SlotBookingRequest(
            PatientId: 1,
            DoctorId: 1,
            ClinicServiceId: created.Service.Id,
            StartTime: NextMonday.ToDateTime(new TimeOnly(9, 0)),
            Reason: "Flu vaccine"));
        Assert.True(booked.Success);

        var (deleted, error) = await _serviceCatalog.DeleteAsync(created.Service.Id);
        Assert.False(deleted);
        Assert.Contains("Deactivate it instead", error);

        var deactivated = await _serviceCatalog.SetActiveAsync(created.Service.Id, false);
        Assert.True(deactivated.Success);

        // Existing appointment stays valid even after its service is deactivated.
        var saved = await _appointments.GetByIdAsync(booked.AppointmentId!.Value);
        Assert.NotNull(saved);
        Assert.Equal(created.Service.Id, saved.ClinicServiceId);
        Assert.Equal(NextMonday.ToDateTime(new TimeOnly(9, 20)), saved.EndTime);

        // Unused service can be deleted cleanly.
        var unused = await _serviceCatalog.CreateAsync(new ClinicService { Name = "Temp Service", DurationMinutes = 15, IsActive = true });
        Assert.True(unused.Success);
        var (deletedUnused, _) = await _serviceCatalog.DeleteAsync(unused.Service!.Id);
        Assert.True(deletedUnused);
    }

    [Fact]
    public async Task ExistingAppointmentWithoutService_RemainsValidAndReschedulable()
    {
        var legacy = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = null,
            StartTime = NextMonday.ToDateTime(new TimeOnly(10, 0)),
            EndTime = NextMonday.ToDateTime(new TimeOnly(10, 45)),
            Reason = "Legacy appointment without service",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = _clock.UtcNow
        };
        _db.Appointments.Add(legacy);
        await _db.SaveChangesAsync();

        var loaded = await _appointments.GetByIdAsync(legacy.Id);
        Assert.NotNull(loaded);
        Assert.Null(loaded.ClinicServiceId);
        Assert.Null(loaded.ClinicService);

        // Patient slot-based reschedule preserves the 45-minute duration even without a service.
        var resched = await _appointments.RescheduleSlotAsync(
            legacy.Id,
            NextMonday.ToDateTime(new TimeOnly(14, 0)),
            isPatientActor: true);
        Assert.True(resched.Success);

        var updated = await _appointments.GetByIdAsync(legacy.Id);
        Assert.NotNull(updated);
        Assert.Equal(NextMonday.ToDateTime(new TimeOnly(14, 0)), updated.StartTime);
        Assert.Equal(NextMonday.ToDateTime(new TimeOnly(14, 45)), updated.EndTime);
    }

    [Fact]
    public async Task GetBookableSlotsAsync_RespectsMinimumNoticeAnd60DayBookingWindow()
    {
        // Fake clock is Monday 2026-12-07 08:10 Manila -> 2-hour notice means earliest start is 10:10 -> first 15-min slot is 10:15.
        var todayResult = await _availability.GetBookableSlotsAsync(
            doctorId: 1,
            date: TodayMonday,
            durationMinutes: 30,
            enforceBookingWindow: true);

        Assert.True(todayResult.IsAvailable);
        Assert.NotEmpty(todayResult.Slots);
        Assert.Equal(TodayMonday.ToDateTime(new TimeOnly(10, 15)), todayResult.Slots[0].Start);
        Assert.Equal(TodayMonday.ToDateTime(new TimeOnly(10, 45)), todayResult.Slots[0].End);

        // Exactly on the 2-hour boundary (08:00 -> 10:00 is allowed).
        _fakeTime.SetUtcNow(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero));
        var exactNoticeResult = await _availability.GetBookableSlotsAsync(1, TodayMonday, 30, enforceBookingWindow: true);
        Assert.Equal(TodayMonday.ToDateTime(new TimeOnly(10, 0)), exactNoticeResult.Slots[0].Start);

        // 60-day booking window: day +60 (2027-02-05, Friday) is allowed; day +61 (2027-02-06, Saturday) is rejected.
        var day60 = TodayMonday.AddDays(60);
        var day61 = TodayMonday.AddDays(61);

        var inWindow = await _availability.GetBookableSlotsAsync(1, day60, 30, enforceBookingWindow: true);
        Assert.True(inWindow.IsAvailable);
        Assert.NotEmpty(inWindow.Slots);

        var beyondWindow = await _availability.GetBookableSlotsAsync(1, day61, 30, enforceBookingWindow: true);
        Assert.False(beyondWindow.IsAvailable);
        Assert.Contains("60 days", beyondWindow.Message);
    }

    [Fact]
    public async Task GetBookableSlotsAsync_RespectsSchedulesBreaksLeaveHolidaysAndBookings()
    {
        // Configure Doctor 1: Mon-Fri 09:00-15:00 with 12:00-13:00 break, Saturday off.
        var days = ScheduleService.ClinicDays.Select(d =>
            d == DayOfWeek.Saturday
                ? new DoctorDayScheduleInput(d, false, new TimeOnly(8, 0), new TimeOnly(17, 0), null, null)
                : new DoctorDayScheduleInput(d, true, new TimeOnly(9, 0), new TimeOnly(15, 0), new TimeOnly(12, 0), new TimeOnly(13, 0)))
            .ToList();
        Assert.True((await _scheduleService.SaveDoctorScheduleAsync(1, days)).Success);

        // Add leave on Tuesday 2026-12-15 and holiday on Wednesday 2026-12-16.
        Assert.True((await _scheduleService.AddDoctorLeaveAsync(1, NextMonday.AddDays(1), NextMonday.AddDays(1), "Training")).Success);
        Assert.True((await _scheduleService.AddClinicHolidayAsync(NextMonday.AddDays(2), "Clinic Holiday")).Success);

        // Existing booking for Doctor 1 on Monday 10:00-10:30, and for Patient 1 with Doctor 2 at 13:30-14:00.
        Assert.True((await _appointments.BookSlotAsync(new SlotBookingRequest(2, 1, 1, NextMonday.ToDateTime(new TimeOnly(10, 0)), "Other patient"))).Success);
        Assert.True((await _appointments.BookSlotAsync(new SlotBookingRequest(1, 2, 1, NextMonday.ToDateTime(new TimeOnly(13, 30)), "Own other visit"))).Success);

        // Query 60-minute slots for Patient 1 with Doctor 1 on Monday.
        var slotsRes = await _availability.GetBookableSlotsAsync(
            doctorId: 1,
            date: NextMonday,
            durationMinutes: 60,
            patientId: 1,
            enforceBookingWindow: true);

        Assert.True(slotsRes.IsAvailable);
        // 09:00-10:00 fits before 10:00 booking; 09:15-10:15 overlaps 10:00; 11:15-12:15 overlaps 12:00 break;
        // 13:00-14:00 overlaps patient 1's 13:30-14:00 visit; 14:00-15:00 fits!
        Assert.Contains(slotsRes.Slots, s => s.Start == NextMonday.ToDateTime(new TimeOnly(9, 0)) && s.End == NextMonday.ToDateTime(new TimeOnly(10, 0)));
        Assert.DoesNotContain(slotsRes.Slots, s => s.Start == NextMonday.ToDateTime(new TimeOnly(9, 15)));
        Assert.DoesNotContain(slotsRes.Slots, s => s.Start == NextMonday.ToDateTime(new TimeOnly(11, 15)));
        Assert.DoesNotContain(slotsRes.Slots, s => s.Start == NextMonday.ToDateTime(new TimeOnly(12, 0)));
        Assert.DoesNotContain(slotsRes.Slots, s => s.Start == NextMonday.ToDateTime(new TimeOnly(13, 0)));
        Assert.Contains(slotsRes.Slots, s => s.Start == NextMonday.ToDateTime(new TimeOnly(14, 0)) && s.End == NextMonday.ToDateTime(new TimeOnly(15, 0)));

        // Leave day, holiday, and Saturday off all return unavailable.
        var onLeave = await _availability.GetBookableSlotsAsync(1, NextMonday.AddDays(1), 30);
        Assert.False(onLeave.IsAvailable);
        Assert.Contains("on leave", onLeave.Message);

        var onHoliday = await _availability.GetBookableSlotsAsync(1, NextMonday.AddDays(2), 30);
        Assert.False(onHoliday.IsAvailable);
        Assert.Contains("Clinic Holiday", onHoliday.Message);

        var onSatOff = await _availability.GetBookableSlotsAsync(1, new DateOnly(2026, 12, 19), 30);
        Assert.False(onSatOff.IsAvailable);
        Assert.Contains("Saturday", onSatOff.Message);
    }

    [Fact]
    public async Task BookSlotAsync_RechecksServerSideInsideTransaction_AndBlocksRaceConflictsNoticeAndInactiveServices()
    {
        // Rejects slot within 2-hour notice (fake clock is 08:10, 09:30 is only 80 min away).
        var tooSoon = await _appointments.BookSlotAsync(new SlotBookingRequest(
            PatientId: 1,
            DoctorId: 1,
            ClinicServiceId: 1,
            StartTime: TodayMonday.ToDateTime(new TimeOnly(9, 30)),
            Reason: "Urgent"));
        Assert.False(tooSoon.Success);
        Assert.Contains("2 hours", tooSoon.Error);

        // Rejects slot past 60-day window.
        var tooFar = await _appointments.BookSlotAsync(new SlotBookingRequest(
            PatientId: 1,
            DoctorId: 1,
            ClinicServiceId: 1,
            StartTime: TodayMonday.AddDays(61).ToDateTime(new TimeOnly(9, 0)),
            Reason: "Too far"));
        Assert.False(tooFar.Success);
        Assert.Contains("60 days", tooFar.Error);

        // Rejects inactive service.
        Assert.True((await _serviceCatalog.SetActiveAsync(2, false)).Success);
        var inactiveSvc = await _appointments.BookSlotAsync(new SlotBookingRequest(
            PatientId: 1,
            DoctorId: 1,
            ClinicServiceId: 2,
            StartTime: NextMonday.ToDateTime(new TimeOnly(9, 0)),
            Reason: "Inactive service"));
        Assert.False(inactiveSvc.Success);
        Assert.Contains("no longer active", inactiveSvc.Error);

        // Simulated race condition: Patient 2 books 09:00 first, then Patient 1 submits the same 09:00 slot.
        var first = await _appointments.BookSlotAsync(new SlotBookingRequest(
            PatientId: 2,
            DoctorId: 1,
            ClinicServiceId: 3, // Physical Examination (45 min)
            StartTime: NextMonday.ToDateTime(new TimeOnly(9, 0)),
            Reason: "Physical"));
        Assert.True(first.Success);

        var second = await _appointments.BookSlotAsync(new SlotBookingRequest(
            PatientId: 1,
            DoctorId: 1,
            ClinicServiceId: 1, // 30 min starting at 09:30 overlaps 09:00-09:45
            StartTime: NextMonday.ToDateTime(new TimeOnly(9, 30)),
            Reason: "Overlapping booking"));
        Assert.False(second.Success);
        Assert.True(second.IsConflict);
        Assert.Contains("09:00 to 09:45", second.Error);
        // Patient privacy preserved: never reveals Patient 2's name or reason.
        Assert.DoesNotContain("Maya", second.Error);
        Assert.DoesNotContain("Physical", second.Error);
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
}
