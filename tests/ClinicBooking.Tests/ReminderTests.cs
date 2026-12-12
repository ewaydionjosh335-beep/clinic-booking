using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Tests;

public class ReminderTests
{
    [Fact]
    public async Task ProcessDueRemindersAsync_SendsOnlyForConfirmedAppointmentsWithin24Hours()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        // Monday 2026-12-14 09:00 Asia/Manila (01:00 UTC)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 1, 0, 0, TimeSpan.Zero));
        var clock = ClinicClock.Create(fakeTime);
        var email = new RecordingEmailService();

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var dueConfirmed = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = new DateTime(2026, 12, 15, 9, 0, 0), // exactly 24h away -> DUE
            EndTime = new DateTime(2026, 12, 15, 9, 30, 0),
            Reason = "Due confirmed visit",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = clock.UtcNow.AddDays(-2)
        };
        var tooEarlyConfirmed = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 2,
            DoctorId = 1,
            StartTime = new DateTime(2026, 12, 15, 9, 1, 0), // 24h 01m away -> NOT YET DUE
            EndTime = new DateTime(2026, 12, 15, 9, 31, 0),
            Reason = "Too early visit",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = clock.UtcNow.AddDays(-2)
        };
        var pendingInside24h = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 3,
            DoctorId = 2,
            StartTime = new DateTime(2026, 12, 14, 15, 0, 0), // 6h away, Pending -> NOT SENT
            EndTime = new DateTime(2026, 12, 14, 15, 30, 0),
            Reason = "Pending request",
            Status = AppointmentStatus.Pending,
            CreatedAt = clock.UtcNow.AddDays(-1)
        };
        var cancelledInside24h = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 4,
            DoctorId = 2,
            StartTime = new DateTime(2026, 12, 14, 16, 0, 0), // Cancelled -> NOT SENT
            EndTime = new DateTime(2026, 12, 14, 16, 30, 0),
            Reason = "Cancelled visit",
            Status = AppointmentStatus.Cancelled,
            CreatedAt = clock.UtcNow.AddDays(-1)
        };
        var pastConfirmed = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 5,
            DoctorId = 3,
            StartTime = new DateTime(2026, 12, 14, 8, 30, 0), // Already started -> NOT SENT
            EndTime = new DateTime(2026, 12, 14, 9, 0, 0),
            Reason = "Past visit",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = clock.UtcNow.AddDays(-2)
        };

        db.Appointments.AddRange(dueConfirmed, tooEarlyConfirmed, pendingInside24h, cancelledInside24h, pastConfirmed);
        await db.SaveChangesAsync();

        var reminderService = new AppointmentReminderService(
            db,
            email,
            clock,
            NullLogger<AppointmentReminderService>.Instance);

        var run = await reminderService.ProcessDueRemindersAsync();

        Assert.Equal(1, run.DueCount);
        Assert.Equal(1, run.SentCount);
        Assert.Equal(0, run.FailedCount);

        var sent = Assert.Single(email.Sent);
        Assert.Contains("Appointment Reminder", sent.Subject);
        Assert.Contains(dueConfirmed.BookingReference, sent.Subject);
        Assert.Contains("General Consultation", sent.Body);

        var reloadedDue = await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == dueConfirmed.Id);
        Assert.Equal(clock.UtcNow, reloadedDue.ReminderSentAtUtc);

        var reloadedTooEarly = await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == tooEarlyConfirmed.Id);
        Assert.Null(reloadedTooEarly.ReminderSentAtUtc);
    }

    [Fact]
    public async Task ProcessDueRemindersAsync_NeverSendsTwice_IncludingAfterRestart()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "clinic-reminder-restart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var connString = DatabaseStartupService.ResolveConnectionString("Data Source=clinic.db", tempDir);
            var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 2, 0, 0, TimeSpan.Zero)); // 10:00 Manila
            var email = new RecordingEmailService();

            // First app instance: migrate DB, create confirmed appointment 23h away, run reminder pass twice.
            using (var firstProvider = BuildProvider(connString, fakeTime, email))
            {
                using var scope = firstProvider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Database.MigrateAsync();

                var clock = scope.ServiceProvider.GetRequiredService<ClinicClock>();
                db.Appointments.Add(new Appointment
                {
                    BookingReference = AppointmentService.GenerateBookingReference(),
                    PatientId = 1,
                    DoctorId = 1,
                    StartTime = new DateTime(2026, 12, 15, 9, 0, 0),
                    EndTime = new DateTime(2026, 12, 15, 9, 30, 0),
                    Reason = "Restart persistence test",
                    Status = AppointmentStatus.Confirmed,
                    CreatedAt = clock.UtcNow.AddDays(-2)
                });
                await db.SaveChangesAsync();

                var reminder = scope.ServiceProvider.GetRequiredService<AppointmentReminderService>();
                var pass1 = await reminder.ProcessDueRemindersAsync();
                Assert.Equal(1, pass1.SentCount);

                var pass2 = await reminder.ProcessDueRemindersAsync();
                Assert.Equal(0, pass2.DueCount);
                Assert.Equal(0, pass2.SentCount);
            }

            // Simulate app restart: brand new ServiceProvider pointing to the same SQLite database file.
            fakeTime.Advance(TimeSpan.FromHours(1));
            using (var restartedProvider = BuildProvider(connString, fakeTime, email))
            {
                using var scope = restartedProvider.CreateScope();
                var reminder = scope.ServiceProvider.GetRequiredService<AppointmentReminderService>();
                var afterRestart = await reminder.ProcessDueRemindersAsync();

                Assert.Equal(0, afterRestart.DueCount);
                Assert.Equal(0, afterRestart.SentCount);
            }

            // Exactly 1 email sent across all passes and restart.
            Assert.Single(email.Sent);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Reschedule_ResetsReminderFlag_AndReSendsWhenNewTimeEnters24HourWindow()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        // Monday 2026-12-14 10:00 Asia/Manila (02:00 UTC)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 2, 0, 0, TimeSpan.Zero));
        var clock = ClinicClock.Create(fakeTime);
        var email = new RecordingEmailService();

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var availability = new AvailabilityService(db, clock);
        var appointmentService = new AppointmentService(db, availability, email, clock, NullLogger<AppointmentService>.Instance);
        var reminderService = new AppointmentReminderService(db, email, clock, NullLogger<AppointmentReminderService>.Instance);

        var appt = new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = new DateTime(2026, 12, 15, 9, 0, 0), // 23h away
            EndTime = new DateTime(2026, 12, 15, 9, 30, 0),
            Reason = "Initial visit"
        };
        Assert.True((await appointmentService.CreateAsync(appt, isPatientActor: false)).Success);
        email.Sent.Clear();

        // First reminder sent for 2026-12-15 09:00.
        Assert.Equal(1, (await reminderService.ProcessDueRemindersAsync()).SentCount);
        Assert.NotNull((await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appt.Id)).ReminderSentAtUtc);

        // Editing ONLY the reason (time unchanged) must NOT reset ReminderSentAtUtc.
        appt.Reason = "Updated notes only";
        Assert.True((await appointmentService.UpdateAsync(appt)).Success);
        Assert.NotNull((await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appt.Id)).ReminderSentAtUtc);

        // Reschedule to Thursday 2026-12-17 09:00 -> ReminderSentAtUtc must reset to null.
        email.Sent.Clear();
        var resched = await appointmentService.RescheduleAsync(
            appt.Id,
            new DateTime(2026, 12, 17, 9, 0, 0),
            new DateTime(2026, 12, 17, 9, 30, 0),
            isPatientActor: false);
        Assert.True(resched.Success);
        Assert.Null((await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appt.Id)).ReminderSentAtUtc);

        // Still 71h away -> no reminder yet.
        email.Sent.Clear();
        Assert.Equal(0, (await reminderService.ProcessDueRemindersAsync()).SentCount);

        // Advance clock to Wednesday 2026-12-16 10:00 Manila (23h before new time) -> reminder sends for new time!
        fakeTime.SetUtcNow(new DateTimeOffset(2026, 12, 16, 2, 0, 0, TimeSpan.Zero));
        var secondRun = await reminderService.ProcessDueRemindersAsync();
        Assert.Equal(1, secondRun.SentCount);
        var reminderEmail = Assert.Single(email.Sent);
        Assert.Contains("2026-12-17 09:00", reminderEmail.Body);

        // Does not send a second time for the rescheduled slot.
        Assert.Equal(0, (await reminderService.ProcessDueRemindersAsync()).SentCount);
    }

    [Fact]
    public async Task Failures_DoNotCrashReminderServiceOrBackgroundWorker_AndRetryFailedItems()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 2, 0, 0, TimeSpan.Zero));
        var clock = ClinicClock.Create(fakeTime);
        var email = new RecordingEmailService { FailForEmail = "liam.carter@example.com" };

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var apptFail = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1, // liam.carter@example.com
            DoctorId = 1,
            StartTime = new DateTime(2026, 12, 15, 9, 0, 0),
            EndTime = new DateTime(2026, 12, 15, 9, 30, 0),
            Reason = "Failing SMTP recipient",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = clock.UtcNow.AddDays(-1)
        };
        var apptOk = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 2, // maya.brooks@example.com
            DoctorId = 2,
            StartTime = new DateTime(2026, 12, 15, 10, 0, 0),
            EndTime = new DateTime(2026, 12, 15, 10, 30, 0),
            Reason = "Healthy SMTP recipient",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = clock.UtcNow.AddDays(-1)
        };
        db.Appointments.AddRange(apptFail, apptOk);
        await db.SaveChangesAsync();

        var reminderService = new AppointmentReminderService(db, email, clock, NullLogger<AppointmentReminderService>.Instance);

        // Pass 1: Liam fails SMTP, Maya succeeds; service does NOT throw.
        var pass1 = await reminderService.ProcessDueRemindersAsync();
        Assert.Equal(2, pass1.DueCount);
        Assert.Equal(1, pass1.SentCount);
        Assert.Equal(1, pass1.FailedCount);
        Assert.Null((await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == apptFail.Id)).ReminderSentAtUtc);
        Assert.NotNull((await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == apptOk.Id)).ReminderSentAtUtc);

        // Pass 2: SMTP recovers -> only Liam is retried; Maya is NOT sent twice.
        email.FailForEmail = null;
        var pass2 = await reminderService.ProcessDueRemindersAsync();
        Assert.Equal(1, pass2.DueCount);
        Assert.Equal(1, pass2.SentCount);
        Assert.Equal(0, pass2.FailedCount);
        Assert.Equal(2, email.Sent.Count);

        // BackgroundService wrapper swallows unexpected infrastructure failures without crashing the host.
        var bg = new AppointmentReminderBackgroundService(
            new ThrowingScopeFactory(),
            fakeTime,
            Options.Create(new ClinicOptions()),
            NullLogger<AppointmentReminderBackgroundService>.Instance);
        await bg.RunSinglePassAsync(CancellationToken.None);
    }

    private static ServiceProvider BuildProvider(string connectionString, TimeProvider timeProvider, IEmailService emailService)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(connectionString));
        services.AddSingleton(timeProvider);
        services.AddSingleton(Options.Create(new ClinicOptions()));
        services.AddSingleton<ClinicClock>();
        services.AddSingleton(emailService);
        services.AddScoped<AppointmentReminderService>();
        return services.BuildServiceProvider();
    }

    private sealed class RecordingEmailService : IEmailService
    {
        public string? FailForEmail { get; set; }
        public List<(string ToEmail, string ToName, string Subject, string Body)> Sent { get; } = [];

        public Task SendAsync(string toEmail, string toName, string subject, string body, CancellationToken cancellationToken = default)
        {
            if (string.Equals(toEmail, FailForEmail, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Simulated SMTP outage");
            }

            Sent.Add((toEmail, toName, subject, body));
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("Simulated DI/DB failure");
    }
}
