using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Tests;

public class AvailabilityTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly AvailabilityService _availability;
    private readonly FakeEmailService _email = new();
    private readonly AppointmentService _appointments;

    // Fixed future Monday relative to the fake clock (2026-12-07 08:00 Asia/Manila).
    private static readonly DateOnly FutureMonday = new(2026, 12, 14);

    public AvailabilityTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _clock = ClinicClock.Create(new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero)));
        _availability = new AvailabilityService(_db, _clock);
        _appointments = new AppointmentService(
            _db,
            _availability,
            _email,
            _clock,
            NullLogger<AppointmentService>.Instance);
    }

    [Theory]
    [InlineData(9, 15, 9, 45, true)]  // Partial overlap (starts inside)
    [InlineData(8, 45, 9, 15, true)]  // Partial overlap (ends inside)
    [InlineData(9, 0, 9, 30, true)]   // Exact same slot
    [InlineData(8, 30, 10, 0, true)]  // Encloses existing
    [InlineData(9, 30, 10, 0, false)] // Back-to-back after
    [InlineData(8, 30, 9, 0, false)]  // Back-to-back before
    [InlineData(10, 0, 10, 30, false)] // Disjoint
    public void Overlaps_MatchesExpectedBoundaryRule(int startH, int startM, int endH, int endM, bool expected)
    {
        var existingStart = FutureMonday.ToDateTime(new TimeOnly(9, 0));
        var existingEnd = FutureMonday.ToDateTime(new TimeOnly(9, 30));
        var newStart = FutureMonday.ToDateTime(new TimeOnly(startH, startM));
        var newEnd = FutureMonday.ToDateTime(new TimeOnly(endH, endM));

        Assert.Equal(expected, AvailabilityService.Overlaps(newStart, newEnd, existingStart, existingEnd));
    }

    [Fact]
    public async Task CreateAsync_BlocksSameDoctorOverlap_AndReportsConflictingTime()
    {
        var first = await _appointments.CreateAsync(MakeAppointment(patientId: 1, doctorId: 1, 9, 0, 9, 30));
        Assert.True(first.Success);

        var conflict = await _appointments.CreateAsync(MakeAppointment(patientId: 2, doctorId: 1, 9, 15, 9, 45));

        Assert.False(conflict.Success);
        Assert.True(conflict.IsConflict);
        Assert.Contains("09:00 to 09:30", conflict.Error);
    }

    [Fact]
    public async Task CreateAsync_BlocksSamePatientOverlap_WithDifferentDoctor()
    {
        var first = await _appointments.CreateAsync(MakeAppointment(patientId: 1, doctorId: 1, 9, 0, 9, 30));
        Assert.True(first.Success);

        var conflict = await _appointments.CreateAsync(MakeAppointment(patientId: 1, doctorId: 2, 9, 15, 9, 45));

        Assert.False(conflict.Success);
        Assert.True(conflict.IsConflict);
        Assert.Contains("Liam Carter", conflict.Error);
        Assert.Contains("09:00 to 09:30", conflict.Error);
    }

    [Fact]
    public async Task CreateAsync_AllowsBackToBackAppointments()
    {
        var first = await _appointments.CreateAsync(MakeAppointment(patientId: 1, doctorId: 1, 9, 0, 9, 30));
        var second = await _appointments.CreateAsync(MakeAppointment(patientId: 2, doctorId: 1, 9, 30, 10, 0));

        Assert.True(first.Success);
        Assert.True(second.Success);
    }

    [Fact]
    public async Task CreateAsync_IgnoresCancelledAppointments()
    {
        var appt = MakeAppointment(patientId: 1, doctorId: 1, 9, 0, 9, 30);
        Assert.True((await _appointments.CreateAsync(appt)).Success);
        Assert.True((await _appointments.CancelAsync(appt.Id)).Success);

        var rebooked = await _appointments.CreateAsync(MakeAppointment(patientId: 2, doctorId: 1, 9, 0, 9, 30));

        Assert.True(rebooked.Success);
    }

    [Fact]
    public async Task UpdateAndReschedule_ExcludeCurrentAppointment()
    {
        var appt = MakeAppointment(patientId: 1, doctorId: 1, 9, 0, 9, 30);
        Assert.True((await _appointments.CreateAsync(appt)).Success);

        appt.Reason = "Updated follow-up";
        var updated = await _appointments.UpdateAsync(appt);
        Assert.True(updated.Success);

        var rescheduled = await _appointments.RescheduleAsync(
            appt.Id,
            FutureMonday.ToDateTime(new TimeOnly(9, 15)),
            FutureMonday.ToDateTime(new TimeOnly(9, 45)));
        Assert.True(rescheduled.Success);
    }

    [Fact]
    public async Task CreateAsync_RejectsInactiveDoctor()
    {
        var doctor = await _db.Doctors.FindAsync(3);
        Assert.NotNull(doctor);
        doctor.IsActive = false;
        await _db.SaveChangesAsync();

        var result = await _appointments.CreateAsync(MakeAppointment(patientId: 1, doctorId: 3, 10, 0, 10, 30));

        Assert.False(result.Success);
        Assert.Contains("Inactive doctors", result.Error);
    }

    [Fact]
    public async Task GetAvailableSlotsAsync_ComputesOpenWindows_AndSkipsShortGapsAndCancelled()
    {
        // Book 09:00-09:30, 09:40-10:15 (10-min gap should be skipped), and cancelled 13:00-14:00
        var a1 = MakeAppointment(patientId: 1, doctorId: 1, 9, 0, 9, 30);
        var a2 = MakeAppointment(patientId: 2, doctorId: 1, 9, 40, 10, 15);
        var a3 = MakeAppointment(patientId: 3, doctorId: 1, 13, 0, 14, 0);

        Assert.True((await _appointments.CreateAsync(a1)).Success);
        Assert.True((await _appointments.CreateAsync(a2)).Success);
        Assert.True((await _appointments.CreateAsync(a3)).Success);
        Assert.True((await _appointments.CancelAsync(a3.Id)).Success);

        var slots = await _availability.GetAvailableSlotsAsync(
            doctorId: 1,
            date: FutureMonday,
            now: FutureMonday.AddDays(-1).ToDateTime(new TimeOnly(8, 0)));

        Assert.Equal(2, slots.Count);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(8, 0)), slots[0].Start);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(9, 0)), slots[0].End);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(10, 15)), slots[1].Start);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(17, 0)), slots[1].End);

        var sundaySlots = await _availability.GetAvailableSlotsAsync(doctorId: 1, date: FutureMonday.AddDays(-1));
        Assert.Empty(sundaySlots);
    }

    [Fact]
    public async Task CreateAsync_KeepsAppointmentSavedAndReturnsWarning_WhenEmailFails()
    {
        _email.ShouldThrow = true;
        var appt = MakeAppointment(patientId: 1, doctorId: 1, 14, 0, 14, 30);

        var result = await _appointments.CreateAsync(appt);

        Assert.True(result.Success);
        Assert.NotNull(result.Warning);
        Assert.NotNull(await _db.Appointments.FindAsync(appt.Id));
    }

    private static Appointment MakeAppointment(int patientId, int doctorId, int startH, int startM, int endH, int endM) =>
        new()
        {
            PatientId = patientId,
            DoctorId = doctorId,
            StartTime = FutureMonday.ToDateTime(new TimeOnly(startH, startM)),
            EndTime = FutureMonday.ToDateTime(new TimeOnly(endH, endM)),
            Reason = "Checkup"
        };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class FakeEmailService : IEmailService
    {
        public bool ShouldThrow { get; set; }

        public Task SendAsync(string toEmail, string toName, string subject, string body, CancellationToken cancellationToken = default)
        {
            if (ShouldThrow)
            {
                throw new InvalidOperationException("Simulated SMTP outage");
            }

            return Task.CompletedTask;
        }
    }
}
