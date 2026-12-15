using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using ClinicBooking.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Tests;

public class TimeZoneAndDatabaseTests
{
    [Fact]
    public void ClinicClock_AroundManilaMidnight_TracksManilaDateAndUtcAuditTime()
    {
        // 2026-12-11 15:59:30 UTC == 2026-12-11 23:59:30 Asia/Manila (+08:00)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 15, 59, 30, TimeSpan.Zero));
        var clock = ClinicClock.Create(fakeTime);

        Assert.Equal("Asia/Manila", clock.TimeZoneId);
        Assert.Equal(new DateTime(2026, 12, 11, 23, 59, 30), clock.Now);
        Assert.Equal(DateTimeKind.Unspecified, clock.Now.Kind);
        Assert.Equal(new DateOnly(2026, 12, 11), clock.Today);
        Assert.Equal(new DateTime(2026, 12, 11, 15, 59, 30, DateTimeKind.Utc), clock.UtcNow);
        Assert.Equal(DateTimeKind.Utc, clock.UtcNow.Kind);

        // Advance 1 minute -> still 2026-12-11 in UTC, already 2026-12-12 in Manila.
        fakeTime.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(new DateTime(2026, 12, 12, 0, 0, 30), clock.Now);
        Assert.Equal(new DateOnly(2026, 12, 12), clock.Today);
        Assert.Equal(new DateTime(2026, 12, 11, 16, 0, 30, DateTimeKind.Utc), clock.UtcNow);
    }

    [Fact]
    public void ClinicClock_RespectsConfiguredTimeZone_AndDefaultsBlankToAsiaManila()
    {
        var instant = new DateTimeOffset(2026, 12, 11, 16, 5, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(instant);

        var utcClock = new ClinicClock(fakeTime, Options.Create(new ClinicOptions { TimeZoneId = "UTC" }));
        Assert.Equal(new DateOnly(2026, 12, 11), utcClock.Today);
        Assert.Equal(new DateTime(2026, 12, 11, 16, 5, 0), utcClock.Now);

        var defaultClock = new ClinicClock(fakeTime, Options.Create(new ClinicOptions { TimeZoneId = "   " }));
        Assert.Equal("Asia/Manila", defaultClock.TimeZoneId);
        Assert.Equal(new DateOnly(2026, 12, 12), defaultClock.Today);
        Assert.Equal(new DateTime(2026, 12, 12, 0, 5, 0), defaultClock.Now);
    }

    [Fact]
    public void DateOfBirthValidation_AroundManilaMidnight_UsesClinicDateNotUtc()
    {
        // 23:55 Manila on Dec 11 (15:55 UTC)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 15, 55, 0, TimeSpan.Zero));
        var clock = ClinicClock.Create(fakeTime);
        var services = new ServiceCollection().AddSingleton(clock).BuildServiceProvider();
        var attr = new NotInFutureDateAttribute();
        var dobDec12 = new DateOnly(2026, 12, 12);

        // Before Manila midnight, Dec 12 is still in the future.
        Assert.NotNull(ClinicValidationService.ValidateDateOfBirth(dobDec12, clock));
        var beforeResult = attr.GetValidationResult(dobDec12, new ValidationContext(new object(), services, null));
        Assert.NotEqual(ValidationResult.Success, beforeResult);

        // Advance 10 minutes -> 00:05 Manila on Dec 12 (still Dec 11 UTC).
        fakeTime.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(ClinicValidationService.ValidateDateOfBirth(dobDec12, clock));
        var afterResult = attr.GetValidationResult(dobDec12, new ValidationContext(new object(), services, null));
        Assert.Equal(ValidationResult.Success, afterResult);

        // Dec 13 is still in the future.
        Assert.NotNull(ClinicValidationService.ValidateDateOfBirth(new DateOnly(2026, 12, 13), clock));
    }

    [Fact]
    public async Task AppointmentService_AroundManilaMidnight_StoresLocalClinicTimesAndUtcCreatedAt()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        // 2026-12-11 16:05 UTC == 2026-12-12 00:05 Asia/Manila (Saturday)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 16, 5, 0, TimeSpan.Zero));
        var clock = ClinicClock.Create(fakeTime);

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var availability = new AvailabilityService(db, clock);
        var service = new AppointmentService(db, availability, new NoOpEmailService(), clock, NullLogger<AppointmentService>.Instance);

        var appt = new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            StartTime = new DateTime(2026, 12, 12, 9, 0, 0),
            EndTime = new DateTime(2026, 12, 12, 9, 30, 0),
            Reason = "Morning checkup"
        };

        var createResult = await service.CreateAsync(appt);
        Assert.True(createResult.Success);

        var saved = await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appt.Id);
        Assert.Equal(new DateTime(2026, 12, 12, 9, 0, 0), saved.StartTime);
        Assert.Equal(new DateTime(2026, 12, 12, 9, 30, 0), saved.EndTime);
        Assert.Equal(new DateTime(2026, 12, 11, 16, 5, 0, DateTimeKind.Utc), saved.CreatedAt);

        // Advance to 2026-12-12 01:05 UTC == 2026-12-12 09:05 Asia/Manila.
        // Even though UTC is only 01:05, in Manila 09:00 is already in the past.
        fakeTime.SetUtcNow(new DateTimeOffset(2026, 12, 12, 1, 5, 0, TimeSpan.Zero));

        var pastBooking = await service.CreateAsync(new Appointment
        {
            PatientId = 2,
            DoctorId = 2,
            StartTime = new DateTime(2026, 12, 12, 9, 0, 0),
            EndTime = new DateTime(2026, 12, 12, 9, 30, 0),
            Reason = "Too late in Manila"
        });
        Assert.False(pastBooking.Success);
        Assert.Contains("in the future", pastBooking.Error);

        Assert.False(service.CanModify(saved, isStaffOrAdmin: false));
        var cancelResult = await service.CancelAsync(saved.Id, isPatientActor: true);
        Assert.False(cancelResult.Success);
        Assert.Contains("future appointments", cancelResult.Error);
    }

    [Fact]
    public async Task DashboardsAndDemoSeeder_AroundManilaMidnight_UseManilaCalendarDay()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        // 2026-12-11 16:05 UTC == 2026-12-12 00:05 Asia/Manila (Saturday)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 16, 5, 0, TimeSpan.Zero));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(conn));
        services.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddSingleton(sp => ClinicClock.Create(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IEmailService, NoOpEmailService>();
        services.AddScoped<StaffService>();
        services.AddScoped<PatientService>();
        services.AddScoped<DoctorService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<AppointmentService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedUsers:AdminPassword"] = "Admin#Pass123",
                ["SeedUsers:StaffPassword"] = "Staff#Pass123",
                ["SeedUsers:PatientPassword"] = "Patient#Pass123"
            })
            .Build());

        await using var provider = services.BuildServiceProvider();
        var db = provider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();

        await IdentitySeeder.SeedAsync(provider);
        await DemoDataSeeder.SeedAsync(provider);

        var marker = await db.Appointments.AsNoTracking().SingleAsync(a => a.Reason == "Annual physical checkup");
        // Seeded "today" appointment must land on Manila Saturday 2026-12-12, not UTC Friday 2026-12-11.
        Assert.Equal(new DateTime(2026, 12, 12, 9, 0, 0), marker.StartTime);
        Assert.Equal(new DateTime(2026, 12, 11, 16, 5, 0, DateTimeKind.Utc), marker.CreatedAt);

        // Staff dashboard should show Manila's 2026-12-12 appointments (6 seeded for today, including V6 check-ins).
        var clock = provider.GetRequiredService<ClinicClock>();
        var staffIndex = new Pages.IndexModel(
            provider.GetRequiredService<AppointmentService>(),
            provider.GetRequiredService<PatientService>(),
            provider.GetRequiredService<DoctorService>(),
            provider.GetRequiredService<StaffService>(),
            clock)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "staff-1"), new Claim(ClaimTypes.Role, Roles.Staff)],
                        "TestAuth"))
                }
            }
        };

        await staffIndex.OnGetAsync();
        Assert.Equal(new DateOnly(2026, 12, 12), staffIndex.Today);
        Assert.Equal(6, staffIndex.TodaysAppointments.Count);
        Assert.All(staffIndex.TodaysAppointments, a => Assert.Equal(new DateOnly(2026, 12, 12), DateOnly.FromDateTime(a.StartTime)));

        // Patient dashboard at 00:05 Manila sees today's 09:00 appointment as upcoming.
        var liam = await db.Patients.AsNoTracking().SingleAsync(p => p.Id == 1);
        Assert.NotNull(liam.UserId);
        var patientIndex = new Pages.IndexModel(
            provider.GetRequiredService<AppointmentService>(),
            provider.GetRequiredService<PatientService>(),
            provider.GetRequiredService<DoctorService>(),
            provider.GetRequiredService<StaffService>(),
            clock)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, liam.UserId), new Claim(ClaimTypes.Role, Roles.Patient)],
                        "TestAuth"))
                }
            }
        };

        await patientIndex.OnGetAsync();
        Assert.Contains(patientIndex.UpcomingAppointments, a => a.Id == marker.Id);

        // Advance to 09:05 Manila (01:05 UTC): the 09:00 appointment moves to history.
        fakeTime.SetUtcNow(new DateTimeOffset(2026, 12, 12, 1, 5, 0, TimeSpan.Zero));
        await patientIndex.OnGetAsync();
        Assert.DoesNotContain(patientIndex.UpcomingAppointments, a => a.Id == marker.Id);
        Assert.Contains(patientIndex.HistoryAppointments, a => a.Id == marker.Id);
    }

    [Fact]
    public void ResolveConnectionString_ResolvesRelativeSqlitePathAgainstContentRoot()
    {
        var contentRoot = Path.Combine(Path.GetTempPath(), "clinic-content-root-test");

        var resolvedRelative = DatabaseStartupService.ResolveConnectionString("Data Source=clinic.db", contentRoot);
        var relativeCsb = new SqliteConnectionStringBuilder(resolvedRelative);
        Assert.Equal(Path.GetFullPath(Path.Combine(contentRoot, "clinic.db")), relativeCsb.DataSource);

        var resolvedNested = DatabaseStartupService.ResolveConnectionString("Data Source=data/clinic.db;Cache=Shared", contentRoot);
        var nestedCsb = new SqliteConnectionStringBuilder(resolvedNested);
        Assert.Equal(Path.GetFullPath(Path.Combine(contentRoot, "data", "clinic.db")), nestedCsb.DataSource);
        Assert.Equal(SqliteCacheMode.Shared, nestedCsb.Cache);

        var absolutePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "explicit-clinic.db"));
        var resolvedAbsolute = DatabaseStartupService.ResolveConnectionString($"Data Source={absolutePath}", contentRoot);
        Assert.Equal(absolutePath, new SqliteConnectionStringBuilder(resolvedAbsolute).DataSource);

        var memoryResolved = DatabaseStartupService.ResolveConnectionString("Data Source=:memory:", contentRoot);
        Assert.Equal("Data Source=:memory:", memoryResolved);
    }

    [Fact]
    public async Task MigrateWithBackupAsync_BacksUpExistingDb_AppliesCompositeIndexes_AndPreservesAppointmentTimes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "clinic-migration-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var resolvedConnectionString = DatabaseStartupService.ResolveConnectionString("Data Source=clinic.db", tempDir);
            var dbFilePath = new SqliteConnectionStringBuilder(resolvedConnectionString).DataSource;
            var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 16, 30, 0, TimeSpan.Zero));

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<AppDbContext>(o => o.UseSqlite(resolvedConnectionString));
            services.AddSingleton<TimeProvider>(fakeTime);
            services.AddSingleton(sp => ClinicClock.Create(sp.GetRequiredService<TimeProvider>()));

            await using var provider = services.BuildServiceProvider();

            // Migrate only to the prior migration (before composite indexes and later columns).
            using (var setupScope = provider.CreateScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync("20261211110705_AddIdentityAndPatientUserId");

                // Insert a pre-migration appointment using the older schema directly.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO Appointments (PatientId, DoctorId, StartTime, EndTime, Reason, Status, CreatedAt)
                    VALUES (1, 1, '2026-12-12 09:00:00', '2026-12-12 09:30:00', 'Preserve my local time', 0, '2026-12-11 10:55:19')
                    """);
            }

            // Apply pending migrations with automatic backup.
            var firstRun = await DatabaseStartupService.MigrateWithBackupAsync(provider, resolvedConnectionString, tempDir);

            Assert.Contains(firstRun.AppliedMigrations, m => m.EndsWith("_AddAppointmentTimeIndexes"));
            Assert.NotNull(firstRun.BackupFilePath);
            Assert.True(File.Exists(firstRun.BackupFilePath));
            Assert.Contains("20261211-163000000Z", Path.GetFileName(firstRun.BackupFilePath));

            // Verify backup is a readable pre-migration SQLite snapshot with the original appointment.
            await using (var backupConn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = firstRun.BackupFilePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString()))
            {
                await backupConn.OpenAsync();
                await using var cmd = backupConn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM Appointments WHERE Reason = 'Preserve my local time'";
                var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                Assert.Equal(1, count);
            }

            // Verify composite indexes exist on Appointments and stored times were NOT shifted.
            using (var verifyScope = provider.CreateScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var appt = await db.Appointments.AsNoTracking().SingleAsync();
                Assert.Equal(new DateTime(2026, 12, 12, 9, 0, 0), appt.StartTime);
                Assert.Equal(new DateTime(2026, 12, 12, 9, 30, 0), appt.EndTime);
                Assert.Equal(new DateTime(2026, 12, 11, 10, 55, 19), appt.CreatedAt);
                Assert.Null(appt.ClinicServiceId);
                Assert.Equal(AppointmentStatus.Confirmed, appt.Status);
                Assert.StartsWith("CB-", appt.BookingReference);
            }

            var indexColumns = await GetTableIndexColumnsAsync(dbFilePath, "Appointments");
            Assert.Contains(indexColumns.Values, cols => cols.SequenceEqual(["DoctorId", "StartTime"]));
            Assert.Contains(indexColumns.Values, cols => cols.SequenceEqual(["PatientId", "StartTime"]));

            // Second startup with no pending migrations should NOT create another backup.
            var secondRun = await DatabaseStartupService.MigrateWithBackupAsync(provider, resolvedConnectionString, tempDir);
            Assert.Empty(secondRun.AppliedMigrations);
            Assert.Null(secondRun.BackupFilePath);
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

    private static async Task<Dictionary<string, List<string>>> GetTableIndexColumnsAsync(string dbFilePath, string tableName)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbFilePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        await conn.OpenAsync();

        var indexNames = new List<string>();
        await using (var listCmd = conn.CreateCommand())
        {
            listCmd.CommandText = $"PRAGMA index_list('{tableName}')";
            await using var reader = await listCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                indexNames.Add(reader.GetString(1));
            }
        }

        foreach (var indexName in indexNames)
        {
            var cols = new List<string>();
            await using var infoCmd = conn.CreateCommand();
            infoCmd.CommandText = $"PRAGMA index_info('{indexName}')";
            await using var reader = await infoCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                cols.Add(reader.GetString(2));
            }

            result[indexName] = cols;
        }

        return result;
    }

    private sealed class NoOpEmailService : IEmailService
    {
        public Task SendAsync(string toEmail, string toName, string subject, string body, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
