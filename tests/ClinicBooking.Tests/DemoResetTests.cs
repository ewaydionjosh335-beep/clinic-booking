using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Tests;

public class DemoResetTests
{
    [Fact]
    public async Task DemoDataSeeder_SeedsSchedulesLeaveHolidayServicesAllFiveStatusesAndHistory()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        // Friday 2026-12-11 10:00 Asia/Manila (02:00 UTC)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero));
        await using var provider = BuildProvider(conn, fakeTime);
        var db = provider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();

        await IdentitySeeder.SeedAsync(provider);
        await DemoDataSeeder.SeedAsync(provider);

        // Schedules for all 3 doctors (6 clinic days each = 18 rows), plus 1 leave and 1 holiday
        Assert.Equal(18, await db.DoctorSchedules.CountAsync());
        Assert.Equal(1, await db.DoctorLeaves.CountAsync());
        Assert.Equal(1, await db.ClinicHolidays.CountAsync());
        Assert.Equal(7, await db.ClinicServices.CountAsync());

        // V7 demo entities: doctor profiles, services with rules, group session, online visit with link, ratings, package
        var doctors = await db.Doctors.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
        Assert.All(doctors.Take(3), d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Bio));
            Assert.False(string.IsNullOrWhiteSpace(d.LanguagesSpoken));
        });
        Assert.Equal(1, await db.GroupSessions.CountAsync());
        Assert.Equal(4, await db.AppointmentFeedbacks.CountAsync());
        var pkg = await db.PatientPackages.AsNoTracking().SingleAsync();
        Assert.Equal(3, pkg.RemainingSessions);
        Assert.Equal(5, pkg.TotalSessions);

        // All 7 statuses represented, services linked, booking references unique, and status history recorded
        var appointments = await db.Appointments
            .AsNoTracking()
            .Include(a => a.StatusHistory)
            .ToListAsync();

        Assert.Equal(16, appointments.Count);
        Assert.Contains(appointments, a => a.IsOnline && !string.IsNullOrWhiteSpace(a.MeetingLink));
        Assert.Equal(2, appointments.Count(a => a.GroupSessionId.HasValue));
        Assert.Contains(appointments, a => a.Status == AppointmentStatus.Pending);
        Assert.Contains(appointments, a => a.Status == AppointmentStatus.Confirmed);
        Assert.Contains(appointments, a => a.Status == AppointmentStatus.Arrived);
        Assert.Contains(appointments, a => a.Status == AppointmentStatus.InConsultation);
        Assert.Contains(appointments, a => a.Status == AppointmentStatus.Completed);
        Assert.Contains(appointments, a => a.Status == AppointmentStatus.Cancelled);
        Assert.Contains(appointments, a => a.Status == AppointmentStatus.NoShow);
        Assert.Contains(appointments, a => a.QueueNumber.HasValue && a.ArrivedAtUtc.HasValue);
        Assert.Equal(1, await db.Patients.CountAsync(p => p.GuardianUserId != null));
        Assert.Equal(1, await db.WaitlistEntries.CountAsync());
        Assert.NotNull((await db.Doctors.AsNoTracking().SingleAsync(d => d.Id == 1)).UserId);
        Assert.All(appointments, a =>
        {
            Assert.NotNull(a.ClinicServiceId);
            Assert.StartsWith("CB-", a.BookingReference);
            Assert.NotEmpty(a.StatusHistory);
        });
    }

    [Fact]
    public async Task ResetDemoDataAsync_CreatesBackupBeforeReset_AndReseedsWithFreshDates()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "clinic-demo-reset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var resolvedConn = DatabaseStartupService.ResolveConnectionString("Data Source=clinic.db", tempDir);
            var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 2, 0, 0, TimeSpan.Zero)); // Mon Dec 7 10:00 Manila

            await using var provider = BuildFileProvider(resolvedConn, fakeTime);
            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Database.MigrateAsync();
            }

            await IdentitySeeder.SeedAsync(provider);
            await DemoDataSeeder.SeedAsync(provider);

            // Add an extra custom appointment and advance the clock by 21 days to Dec 28.
            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.Appointments.Add(new Appointment
                {
                    BookingReference = AppointmentService.GenerateBookingReference(),
                    PatientId = 2,
                    DoctorId = 1,
                    ClinicServiceId = 1,
                    StartTime = new DateTime(2026, 12, 8, 15, 0, 0),
                    EndTime = new DateTime(2026, 12, 8, 15, 30, 0),
                    Reason = "Stale pre-reset appointment",
                    Status = AppointmentStatus.Confirmed,
                    CreatedAt = fakeTime.GetUtcNow().UtcDateTime
                });
                await db.SaveChangesAsync();
            }

            fakeTime.SetUtcNow(new DateTimeOffset(2026, 12, 28, 2, 0, 0, TimeSpan.Zero)); // Mon Dec 28 10:00 Manila

            var reset = await DemoDataSeeder.ResetDemoDataAsync(provider, resolvedConn, tempDir);

            Assert.NotNull(reset.BackupFilePath);
            Assert.True(File.Exists(reset.BackupFilePath));
            Assert.Contains("pre-reset", Path.GetFileName(reset.BackupFilePath));
            Assert.Equal(18, reset.SchedulesSeeded);
            Assert.Equal(1, reset.LeavesSeeded);
            Assert.Equal(1, reset.HolidaysSeeded);
            Assert.Equal(16, reset.AppointmentsSeeded);
            Assert.Equal(1, reset.DependentsSeeded);
            Assert.Equal(1, reset.WaitlistEntriesSeeded);
            Assert.Equal(1, reset.GroupSessionsSeeded);
            Assert.Equal(4, reset.FeedbacksSeeded);
            Assert.Equal(1, reset.PackagesSeeded);

            // Backup preserves the stale pre-reset appointment.
            await using (var backupConn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = reset.BackupFilePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString()))
            {
                await backupConn.OpenAsync();
                await using var cmd = backupConn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM Appointments WHERE Reason = 'Stale pre-reset appointment'";
                Assert.Equal(1, Convert.ToInt32(await cmd.ExecuteScalarAsync()));
            }

            // Live DB has fresh Dec 28 dates and no stale appointment.
            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                Assert.False(await db.Appointments.AnyAsync(a => a.Reason == "Stale pre-reset appointment"));
                var marker = await db.Appointments.AsNoTracking().SingleAsync(a => a.Reason == "Annual physical checkup");
                Assert.Equal(new DateTime(2026, 12, 28, 9, 0, 0), marker.StartTime);
            }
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

    private static ServiceProvider BuildProvider(SqliteConnection conn, TimeProvider timeProvider)
    {
        var services = new ServiceCollection();
        ConfigureCommon(services, timeProvider);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(conn));
        return services.BuildServiceProvider();
    }

    private static ServiceProvider BuildFileProvider(string connectionString, TimeProvider timeProvider)
    {
        var services = new ServiceCollection();
        ConfigureCommon(services, timeProvider);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(connectionString));
        return services.BuildServiceProvider();
    }

    private static void ConfigureCommon(ServiceCollection services, TimeProvider timeProvider)
    {
        services.AddLogging();
        services.AddIdentityCore<IdentityUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddSingleton(timeProvider);
        services.AddSingleton(Options.Create(new ClinicOptions()));
        services.AddSingleton<ClinicClock>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedUsers:AdminPassword"] = "Admin#Pass123",
                ["SeedUsers:StaffPassword"] = "Staff#Pass123",
                ["SeedUsers:DoctorPassword"] = "Doctor#Pass123",
                ["SeedUsers:PatientPassword"] = "Patient#Pass123"
            })
            .Build());
    }
}
