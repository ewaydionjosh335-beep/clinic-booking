using System.Reflection;
using System.Security.Claims;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Tests;

public class PackageTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly FakeTimeProvider _timeProvider;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly PackageService _packages;
    private readonly PatientService _patients;
    private readonly AppointmentService _appointments;
    private readonly AvailabilityService _availability;
    private readonly GroupSessionService _groupSessions;
    private readonly ClinicServiceCatalog _catalog;

    // Monday 2026-12-14 08:00 Asia/Manila (00:00 UTC)
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly DateOnly Tomorrow = new(2026, 12, 15);

    public PackageTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
        services.AddIdentityCore<IdentityUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>();

        _timeProvider = new FakeTimeProvider(FixedUtcNow);
        services.AddSingleton<TimeProvider>(_timeProvider);
        services.AddSingleton(sp => ClinicClock.Create(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IEmailService, NullEmailService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<ClinicServiceCatalog>();
        services.AddScoped<ServiceBookingRuleService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<PatientService>();
        services.AddScoped<PackageService>();
        services.AddScoped<AppointmentService>();
        services.AddScoped<GroupSessionService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();
        IdentitySeeder.SeedAsync(_provider).GetAwaiter().GetResult();

        _db.Users.Add(new IdentityUser { Id = "user-p1", UserName = "liam.carter@example.com", Email = "liam.carter@example.com" });
        _db.SaveChanges();

        var p1 = _db.Patients.Single(p => p.Id == 1);
        p1.UserId = "user-p1";
        _db.Patients.Add(new Patient
        {
            FirstName = "Leo",
            LastName = "Carter",
            Email = "liam.carter@example.com",
            Phone = "555-0101",
            DateOfBirth = new DateOnly(2019, 4, 10),
            GuardianUserId = "user-p1",
            Relationship = "Child",
            CreatedAt = FixedUtcNow.UtcDateTime
        });
        _db.SaveChanges();

        _clock = _provider.GetRequiredService<ClinicClock>();
        _packages = _provider.GetRequiredService<PackageService>();
        _patients = _provider.GetRequiredService<PatientService>();
        _appointments = _provider.GetRequiredService<AppointmentService>();
        _availability = _provider.GetRequiredService<AvailabilityService>();
        _groupSessions = _provider.GetRequiredService<GroupSessionService>();
        _catalog = _provider.GetRequiredService<ClinicServiceCatalog>();
    }

    [Fact]
    public async Task ReservationAndConsumption_ReserveOnBook_AndConsumeOnComplete()
    {
        var tpl = (await _packages.CreateTemplateAsync(
            new PackageTemplate { Name = "5-Visit Consultation Pack", TotalSessions = 5, ValidityDays = 90, IsActive = true },
            serviceIds: [1, 2])).Template!;

        // Must confirm offline payment to assign.
        var noPayment = await _packages.AssignToPatientAsync(1, tpl.Id, "staff@clinic.example (Staff)", offlinePaymentConfirmed: false);
        Assert.False(noPayment.Success);

        var assigned = await _packages.AssignToPatientAsync(1, tpl.Id, "staff@clinic.example (Staff)", offlinePaymentConfirmed: true);
        Assert.True(assigned.Success);
        var pkg = assigned.Package!;
        Assert.Equal("staff@clinic.example (Staff)", pkg.AssignedBy);
        Assert.Equal(Today, pkg.AssignedDate);
        Assert.Equal(Today.AddDays(90), pkg.ExpiresOn);
        Assert.Equal(5, pkg.RemainingSessions);

        // Book today at 10:30 using package -> reserves 1 session.
        var booked = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Today.ToDateTime(new TimeOnly(10, 30)), "Wellness visit", PatientPackageId: pkg.Id),
            isPatientActor: true);
        Assert.True(booked.Success);

        var afterBookPkg = await _db.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkg.Id);
        Assert.Equal(1, afterBookPkg.ReservedSessions);
        Assert.Equal(0, afterBookPkg.ConsumedSessions);
        Assert.Equal(4, afterBookPkg.RemainingSessions);

        var afterBookAppt = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == booked.AppointmentId!.Value);
        Assert.Equal(pkg.Id, afterBookAppt.PatientPackageId);
        Assert.Equal(PackageSessionState.Reserved, afterBookAppt.PackageSessionState);

        // Confirm -> CheckIn -> Start -> Complete -> consumes reserved session.
        Assert.True((await _appointments.ConfirmAsync(afterBookAppt.Id, "staff@clinic.example (Staff)")).Success);
        Assert.True((await _appointments.CheckInAsync(afterBookAppt.Id, "staff@clinic.example (Staff)")).Success);
        Assert.True((await _appointments.StartConsultationAsync(afterBookAppt.Id, "dr@clinic.example (Doctor)")).Success);
        Assert.True((await _appointments.CompleteAsync(afterBookAppt.Id, "dr@clinic.example (Doctor)")).Success);

        var afterCompletePkg = await _db.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkg.Id);
        Assert.Equal(0, afterCompletePkg.ReservedSessions);
        Assert.Equal(1, afterCompletePkg.ConsumedSessions);
        Assert.Equal(4, afterCompletePkg.RemainingSessions);

        var afterCompleteAppt = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == afterBookAppt.Id);
        Assert.Equal(PackageSessionState.Consumed, afterCompleteAppt.PackageSessionState);
    }

    [Fact]
    public async Task ReleaseAndNoShowPolicy_ReleaseOnCancelDeclineAndDefaultNoShow_ConsumeWhenPolicyEnabled()
    {
        var tpl = (await _packages.CreateTemplateAsync(
            new PackageTemplate { Name = "3-Visit Pack", TotalSessions = 3, ValidityDays = 30, IsActive = true },
            serviceIds: [1])).Template!;

        var pkg = (await _packages.AssignToPatientAsync(1, tpl.Id, "staff@clinic.example (Staff)", offlinePaymentConfirmed: true)).Package!;

        // 1. Cancel releases reserved session.
        var b1 = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Visit 1", PatientPackageId: pkg.Id),
            isPatientActor: true);
        Assert.True(b1.Success);
        Assert.True((await _appointments.CancelAsync(b1.AppointmentId!.Value, isPatientActor: false, actor: "staff")).Success);

        var pAfterCancel = await _db.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkg.Id);
        Assert.Equal(0, pAfterCancel.ReservedSessions);
        Assert.Equal(3, pAfterCancel.RemainingSessions);
        Assert.Equal(PackageSessionState.Released, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == b1.AppointmentId)).PackageSessionState);

        // 2. Decline releases reserved session.
        var b2 = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Tomorrow.ToDateTime(new TimeOnly(10, 0)), "Visit 2", PatientPackageId: pkg.Id),
            isPatientActor: true);
        Assert.True(b2.Success);
        Assert.True((await _appointments.DeclineAsync(b2.AppointmentId!.Value, "Doctor unavailable", actor: "staff")).Success);

        var pAfterDecline = await _db.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkg.Id);
        Assert.Equal(0, pAfterDecline.ReservedSessions);
        Assert.Equal(3, pAfterDecline.RemainingSessions);
        Assert.Equal(PackageSessionState.Released, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == b2.AppointmentId)).PackageSessionState);

        // 3. No-Show with default ConsumePackageSessionOnNoShow = false -> releases session.
        var b3 = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Today.ToDateTime(new TimeOnly(10, 0)), "Visit 3", PatientPackageId: pkg.Id),
            isPatientActor: false);
        Assert.True(b3.Success);

        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 2, 20, 0, TimeSpan.Zero)); // 10:20 Manila (past 15-min grace)
        Assert.True((await _appointments.MarkNoShowAsync(b3.AppointmentId!.Value, "dr")).Success);

        var pAfterDefaultNoShow = await _db.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkg.Id);
        Assert.Equal(0, pAfterDefaultNoShow.ReservedSessions);
        Assert.Equal(0, pAfterDefaultNoShow.ConsumedSessions);
        Assert.Equal(3, pAfterDefaultNoShow.RemainingSessions);
        Assert.Equal(PackageSessionState.Released, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == b3.AppointmentId)).PackageSessionState);

        // 4. No-Show with ConsumePackageSessionOnNoShow = true -> consumes session!
        var consumeAppointments = new AppointmentService(
            _db,
            _availability,
            new NullEmailService(),
            _clock,
            NullLogger<AppointmentService>.Instance,
            Options.Create(new ClinicOptions { ConsumePackageSessionOnNoShow = true }));

        var b4 = await consumeAppointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Today.ToDateTime(new TimeOnly(11, 0)), "Visit 4", PatientPackageId: pkg.Id),
            isPatientActor: false);
        Assert.True(b4.Success);

        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 3, 20, 0, TimeSpan.Zero)); // 11:20 Manila
        Assert.True((await consumeAppointments.MarkNoShowAsync(b4.AppointmentId!.Value, "dr")).Success);

        var pAfterPolicyNoShow = await _db.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkg.Id);
        Assert.Equal(0, pAfterPolicyNoShow.ReservedSessions);
        Assert.Equal(1, pAfterPolicyNoShow.ConsumedSessions);
        Assert.Equal(2, pAfterPolicyNoShow.RemainingSessions);
        Assert.Equal(PackageSessionState.Consumed, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == b4.AppointmentId)).PackageSessionState);
    }

    [Fact]
    public async Task ExpiryExhaustionCancellationServiceMismatch_AndNoDependentSharing_AreEnforced()
    {
        var dependent = await _db.Patients.SingleAsync(p => p.GuardianUserId == "user-p1");

        var tpl = (await _packages.CreateTemplateAsync(
            new PackageTemplate { Name = "1-Session Consultation", TotalSessions = 1, ValidityDays = 5, IsActive = true },
            serviceIds: [1])).Template!;

        var p1Pkg = (await _packages.AssignToPatientAsync(1, tpl.Id, "staff@clinic.example (Staff)", offlinePaymentConfirmed: true)).Package!;

        // 1. Guardian's package cannot be used for dependent (Leo) -> rejected and excluded from eligible options.
        Assert.Empty(await _packages.GetEligibleForBookingAsync(dependent.Id, 1));
        Assert.Single(await _packages.GetEligibleForBookingAsync(1, 1));

        var depAttempt = await _appointments.BookSlotAsync(
            new SlotBookingRequest(dependent.Id, 1, 1, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Dependent using guardian pack", PatientPackageId: p1Pkg.Id),
            isPatientActor: true);
        Assert.False(depAttempt.Success);
        Assert.Contains("different patient record", depAttempt.Error, StringComparison.OrdinalIgnoreCase);

        // 2. Uncovered service (service 2) rejected.
        var wrongService = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 2, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Wrong service", PatientPackageId: p1Pkg.Id),
            isPatientActor: true);
        Assert.False(wrongService.Success);
        Assert.Contains("does not cover", wrongService.Error, StringComparison.OrdinalIgnoreCase);

        // 3. Exhausted package (use the 1 remaining session, then try a second booking) rejected.
        var first = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Tomorrow.ToDateTime(new TimeOnly(10, 0)), "Only session", PatientPackageId: p1Pkg.Id),
            isPatientActor: true);
        Assert.True(first.Success);

        var exhausted = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Tomorrow.ToDateTime(new TimeOnly(11, 0)), "Over limit", PatientPackageId: p1Pkg.Id),
            isPatientActor: true);
        Assert.False(exhausted.Success);
        Assert.Contains("no remaining sessions", exhausted.Error, StringComparison.OrdinalIgnoreCase);

        // 4. Cancelled package rejected (requires reason).
        var cancelPkg = (await _packages.AssignToPatientAsync(1, tpl.Id, "staff@clinic.example (Staff)", offlinePaymentConfirmed: true)).Package!;
        Assert.False((await _packages.CancelPatientPackageAsync(cancelPkg.Id, "   ", "admin@clinic.example (Admin)")).Success);
        Assert.True((await _packages.CancelPatientPackageAsync(cancelPkg.Id, "Refunded", "admin@clinic.example (Admin)")).Success);

        var cancelledAttempt = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Tomorrow.ToDateTime(new TimeOnly(13, 0)), "Cancelled pack", PatientPackageId: cancelPkg.Id),
            isPatientActor: true);
        Assert.False(cancelledAttempt.Success);
        Assert.Contains("cancelled", cancelledAttempt.Error, StringComparison.OrdinalIgnoreCase);

        // 5. Expired package rejected after clock passes ExpiresOn (assigned Dec 14, validity 5 days -> expires Dec 19).
        var expiringPkg = (await _packages.AssignToPatientAsync(1, tpl.Id, "staff@clinic.example (Staff)", offlinePaymentConfirmed: true)).Package!;
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero)); // Dec 20 Manila -> expired!

        Assert.Empty(await _packages.GetEligibleForBookingAsync(1, 1));
        var expiredAttempt = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, new DateOnly(2026, 12, 21).ToDateTime(new TimeOnly(9, 0)), "Expired pack", PatientPackageId: expiringPkg.Id),
            isPatientActor: true);
        Assert.False(expiredAttempt.Success);
        Assert.Contains("expired", expiredAttempt.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConcurrentBookings_WithOneSessionRemaining_ProduceExactlyOneBooking()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"clinic-pkg-concurrency-{Guid.NewGuid():N}.db");
        try
        {
            var connStr = $"Data Source={tempDbPath};Default Timeout=10";
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connStr).Options;

            int pkgId;
            await using (var setupDb = new AppDbContext(options))
            {
                await setupDb.Database.EnsureCreatedAsync();
                var clock = ClinicClock.Create(new FakeTimeProvider(FixedUtcNow));
                var pkgSvc = new PackageService(setupDb, clock);
                var tpl = (await pkgSvc.CreateTemplateAsync(
                    new PackageTemplate { Name = "Last-Session Pack", TotalSessions = 1, ValidityDays = 30, IsActive = true },
                    serviceIds: [1])).Template!;
                pkgId = (await pkgSvc.AssignToPatientAsync(1, tpl.Id, "staff", offlinePaymentConfirmed: true)).Package!.Id;
            }

            async Task<AppointmentResult> AttemptBookAsync(int doctorId, int hour)
            {
                await using var db = new AppDbContext(options);
                var clock = ClinicClock.Create(new FakeTimeProvider(FixedUtcNow));
                var avail = new AvailabilityService(db, clock);
                var apptSvc = new AppointmentService(db, avail, new NullEmailService(), clock, NullLogger<AppointmentService>.Instance);
                return await apptSvc.BookSlotAsync(
                    new SlotBookingRequest(1, doctorId, 1, Tomorrow.ToDateTime(new TimeOnly(hour, 0)), $"Concurrent {hour}", PatientPackageId: pkgId),
                    isPatientActor: true);
            }

            // Two simultaneous bookings at non-overlapping times racing for the single remaining session.
            var results = await Task.WhenAll(AttemptBookAsync(1, 9), AttemptBookAsync(2, 11));
            Assert.Equal(1, results.Count(r => r.Success));
            Assert.Equal(1, results.Count(r => !r.Success));

            await using var verifyDb = new AppDbContext(options);
            var pkg = await verifyDb.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkgId);
            Assert.Equal(1, pkg.ReservedSessions);
            Assert.Equal(0, pkg.RemainingSessions);
            Assert.Equal(1, await verifyDb.Appointments.CountAsync(a => a.PatientPackageId == pkgId));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(tempDbPath)) File.Delete(tempDbPath);
            if (File.Exists(tempDbPath + "-wal")) File.Delete(tempDbPath + "-wal");
            if (File.Exists(tempDbPath + "-shm")) File.Delete(tempDbPath + "-shm");
        }
    }

    [Fact]
    public async Task Permissions_EnforceAdminForTemplatesAndCancel_StaffForAssign_PatientForMyPackages()
    {
        var templatesAuth = typeof(Pages.Packages.TemplatesModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(templatesAuth);
        Assert.Equal(Roles.Admin, templatesAuth.Roles);

        var createAuth = typeof(Pages.Packages.CreateTemplateModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(createAuth);
        Assert.Equal(Roles.Admin, createAuth.Roles);

        var editAuth = typeof(Pages.Packages.EditTemplateModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(editAuth);
        Assert.Equal(Roles.Admin, editAuth.Roles);

        var indexAuth = typeof(Pages.Packages.IndexModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(indexAuth);
        Assert.Equal(Roles.AdminOrStaff, indexAuth.Roles);

        var myPackagesAuth = typeof(Pages.Packages.MyPackagesModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(myPackagesAuth);
        Assert.Equal(Roles.Patient, myPackagesAuth.Roles);

        // Staff CAN assign a package, but CANNOT cancel a package (Admin only).
        var tpl = (await _packages.CreateTemplateAsync(
            new PackageTemplate { Name = "Perm Pack", TotalSessions = 2, ValidityDays = 30, IsActive = true },
            serviceIds: [1])).Template!;

        var staffPrincipal = MakePrincipal("staff-1", "staff@clinic.example", Roles.Staff);
        var staffPage = AttachContext(new Pages.Packages.IndexModel(_packages, _patients, _clock), staffPrincipal);
        staffPage.AssignInput = new Pages.Packages.IndexModel.AssignPackageInput
        {
            PatientId = 1,
            TemplateId = tpl.Id,
            OfflinePaymentConfirmed = true
        };
        Assert.IsType<RedirectToPageResult>(await staffPage.OnPostAssignAsync());

        var pkg = await _db.PatientPackages.AsNoTracking().SingleAsync();
        staffPage.CancellationReason = "Staff attempting cancel";
        Assert.IsType<ForbidResult>(await staffPage.OnPostCancelAsync(pkg.Id));
        Assert.False((await _db.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkg.Id)).IsCancelled);

        // Admin CAN cancel the package.
        var adminPrincipal = MakePrincipal("admin-1", "admin@clinic.example", Roles.Admin);
        var adminPage = AttachContext(new Pages.Packages.IndexModel(_packages, _patients, _clock), adminPrincipal);
        adminPage.CancellationReason = "Admin approved cancellation";
        Assert.IsType<RedirectToPageResult>(await adminPage.OnPostCancelAsync(pkg.Id));
        Assert.True((await _db.PatientPackages.AsNoTracking().SingleAsync(p => p.Id == pkg.Id)).IsCancelled);
    }

    private static ClaimsPrincipal MakePrincipal(string userId, string email, string role) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Name, email),
            new Claim(ClaimTypes.Role, role)
        ], "TestAuth"));

    private static TPage AttachContext<TPage>(TPage page, ClaimsPrincipal user) where TPage : PageModel
    {
        var httpContext = new DefaultHttpContext { User = user };
        page.PageContext = new PageContext { HttpContext = httpContext };
        page.TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider());
        return page;
    }

    public void Dispose()
    {
        _provider.Dispose();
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

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private readonly Dictionary<string, object?> _data = [];
        public IDictionary<string, object?> LoadTempData(HttpContext context) => _data;
        public void SaveTempData(HttpContext context, IDictionary<string, object?> values)
        {
            _data.Clear();
            foreach (var kvp in values)
            {
                _data[kvp.Key] = kvp.Value;
            }
        }
    }
}
