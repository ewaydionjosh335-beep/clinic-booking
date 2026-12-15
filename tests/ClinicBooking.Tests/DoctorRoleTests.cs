using System.Security.Claims;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Tests;

public class DoctorRoleTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly FakeTimeProvider _timeProvider;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly UserManager<IdentityUser> _userManager;
    private readonly StaffService _staffService;
    private readonly DoctorService _doctorService;
    private readonly DoctorAccountService _doctorAccountService;
    private readonly PatientService _patientService;
    private readonly AvailabilityService _availabilityService;
    private readonly CalendarService _calendarService;
    private readonly AppointmentService _appointmentService;

    // 2026-12-14 08:00 Asia/Manila (00:00 UTC), Monday.
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly DateOnly Tomorrow = new(2026, 12, 15);

    public DoctorRoleTests()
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
        services.AddScoped<StaffService>();
        services.AddScoped<DoctorService>();
        services.AddScoped<DoctorAccountService>();
        services.AddScoped<PatientService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<CalendarService>();
        services.AddSingleton<IEmailService, NullEmailService>();
        services.AddScoped<AppointmentService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();

        IdentitySeeder.SeedAsync(_provider).GetAwaiter().GetResult();

        _clock = _provider.GetRequiredService<ClinicClock>();
        _userManager = _provider.GetRequiredService<UserManager<IdentityUser>>();
        _staffService = _provider.GetRequiredService<StaffService>();
        _doctorService = _provider.GetRequiredService<DoctorService>();
        _doctorAccountService = _provider.GetRequiredService<DoctorAccountService>();
        _patientService = _provider.GetRequiredService<PatientService>();
        _availabilityService = _provider.GetRequiredService<AvailabilityService>();
        _calendarService = _provider.GetRequiredService<CalendarService>();
        _appointmentService = _provider.GetRequiredService<AppointmentService>();
    }

    [Fact]
    public async Task DoctorAccountService_CreatesLinkedAccount_BlocksDuplicate_AndSupportsDeactivateReactivate()
    {
        var created = await _doctorAccountService.CreateAsync(1, "clara.reyes@clinic.example", "Doctor#Pass1");
        Assert.True(created.Success);
        Assert.NotNull(created.User);
        Assert.True(await _userManager.IsInRoleAsync(created.User, Roles.Doctor));

        var linkedDoctor = await _doctorService.GetByUserIdAsync(created.User.Id);
        Assert.NotNull(linkedDoctor);
        Assert.Equal(1, linkedDoctor.Id);

        // Cannot create a second account for an already linked doctor.
        var duplicateDoctor = await _doctorAccountService.CreateAsync(1, "clara2@clinic.example", "Doctor#Pass1");
        Assert.False(duplicateDoctor.Success);

        // Unique index enforces that the same UserId cannot be attached to a second doctor.
        var doc2 = await _db.Doctors.SingleAsync(d => d.Id == 2);
        doc2.UserId = created.User.Id;
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
        _db.ChangeTracker.Clear();

        // Deactivate and reactivate behave like Staff accounts.
        var deactivated = await _doctorAccountService.DeactivateAsync(created.User.Id);
        Assert.True(deactivated.Success);
        Assert.True(_staffService.IsDeactivated(await _userManager.FindByIdAsync(created.User.Id)));

        var accountsAfterDeactivate = await _doctorAccountService.GetAllAsync();
        Assert.False(Assert.Single(accountsAfterDeactivate).AccountIsActive);

        var reactivated = await _doctorAccountService.ReactivateAsync(created.User.Id);
        Assert.True(reactivated.Success);
        Assert.False(_staffService.IsDeactivated(await _userManager.FindByIdAsync(created.User.Id)));

        var accountsAfterReactivate = await _doctorAccountService.GetAllAsync();
        Assert.True(Assert.Single(accountsAfterReactivate).AccountIsActive);
    }

    [Fact]
    public async Task DemoDataSeeder_SeedsDemoDoctor_WhenSecretConfigured_AndSkipsWithWarningWhenMissing()
    {
        // Missing secret: skips with a warning and leaves Doctor 1 unlinked.
        var warnings = new List<string>();
        await using (var missingProvider = BuildSeedProvider(new Dictionary<string, string?>(), warnings))
        {
            await IdentitySeeder.SeedAsync(missingProvider);
            await DemoDataSeeder.SeedAsync(missingProvider);

            var um = missingProvider.GetRequiredService<UserManager<IdentityUser>>();
            var db = missingProvider.GetRequiredService<AppDbContext>();
            Assert.Null(await um.FindByEmailAsync(DemoDataSeeder.DemoDoctorEmail));
            Assert.Null((await db.Doctors.AsNoTracking().SingleAsync(d => d.Id == 1)).UserId);
            Assert.Contains(warnings, w => w.Contains("SeedUsers:DoctorPassword", StringComparison.Ordinal));
        }

        // Configured secret: seeds Doctor account in Doctor role and links to Doctor 1.
        var configuredWarnings = new List<string>();
        await using (var configuredProvider = BuildSeedProvider(
            new Dictionary<string, string?> { ["SeedUsers:DoctorPassword"] = "DoctorDemo#2026" },
            configuredWarnings))
        {
            await IdentitySeeder.SeedAsync(configuredProvider);
            await DemoDataSeeder.SeedAsync(configuredProvider);

            var um = configuredProvider.GetRequiredService<UserManager<IdentityUser>>();
            var db = configuredProvider.GetRequiredService<AppDbContext>();
            var doctorUser = await um.FindByEmailAsync(DemoDataSeeder.DemoDoctorEmail);
            Assert.NotNull(doctorUser);
            Assert.True(await um.IsInRoleAsync(doctorUser, Roles.Doctor));

            var doc1 = await db.Doctors.AsNoTracking().SingleAsync(d => d.Id == 1);
            Assert.Equal(doctorUser.Id, doc1.UserId);
        }
    }

    [Fact]
    public async Task DoctorDashboard_Calendar_AndAppointments_ShowOnlyOwnData_EvenWithTamperedDoctorId()
    {
        var doc1User = (await _doctorAccountService.CreateAsync(1, "clara.reyes@clinic.example", "Doctor#Pass1")).User!;
        var doc1Principal = MakeDoctorPrincipal(doc1User);

        var doc1Today = SeedAppointment(patientId: 1, doctorId: 1, Today, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Doc 1 today");
        var doc1Upcoming = SeedAppointment(patientId: 2, doctorId: 1, Tomorrow, 10, 0, 10, 30, AppointmentStatus.Confirmed, "Doc 1 upcoming");
        var doc2Today = SeedAppointment(patientId: 3, doctorId: 2, Today, 11, 0, 11, 30, AppointmentStatus.Confirmed, "Doc 2 secret today");
        var doc2Upcoming = SeedAppointment(patientId: 4, doctorId: 2, Tomorrow, 14, 0, 14, 30, AppointmentStatus.Confirmed, "Doc 2 secret upcoming");
        await _db.SaveChangesAsync();

        // Dashboard shows only Doctor 1's today + upcoming appointments.
        var dashboard = AttachContext(
            new Pages.IndexModel(_appointmentService, _patientService, _doctorService, _staffService, _clock),
            doc1Principal);
        await dashboard.OnGetAsync();

        Assert.True(dashboard.IsDoctor);
        Assert.Equal(1, dashboard.OwnDoctor!.Id);
        Assert.Equal([doc1Today.Id], dashboard.DoctorTodaysAppointments.Select(a => a.Id).ToList());
        Assert.Equal([doc1Upcoming.Id], dashboard.DoctorUpcomingAppointments.Select(a => a.Id).ToList());

        // Calendar Day & Week ignore tampered ?doctorId=2 and expose only Doctor 1.
        foreach (var viewMode in new[] { "day", "week" })
        {
            var calPage = AttachContext(new Pages.Calendar.IndexModel(_calendarService, _doctorService), doc1Principal);
            calPage.View = viewMode;
            calPage.Date = Today;
            calPage.DoctorId = 2; // Tampered URL query parameter!

            var calResult = await calPage.OnGetAsync();
            Assert.IsType<PageResult>(calResult);
            Assert.True(calPage.IsDoctorView);
            Assert.Equal(1, calPage.DoctorId);
            Assert.False(calPage.Calendar.CanBookFromSlots);
            Assert.All(calPage.Calendar.ActiveDoctors, d => Assert.Equal(1, d.Id));
            Assert.All(calPage.Calendar.Columns, c => Assert.Equal(1, c.DoctorId));

            var loadedApptIds = calPage.Calendar.Columns.SelectMany(c => c.Appointments).Select(a => a.Id).ToList();
            Assert.DoesNotContain(doc2Today.Id, loadedApptIds);
            Assert.DoesNotContain(doc2Upcoming.Id, loadedApptIds);
        }

        // Appointments list ignores tampered ?doctorId=2 and shows only Doctor 1.
        var apptIndex = AttachContext(
            new Pages.Appointments.IndexModel(_appointmentService, _doctorService, _patientService),
            doc1Principal);
        apptIndex.DoctorId = 2; // Tampered URL query parameter!

        var listResult = await apptIndex.OnGetAsync();
        Assert.IsType<PageResult>(listResult);
        Assert.Equal(1, apptIndex.DoctorId);
        Assert.All(apptIndex.Appointments, a => Assert.Equal(1, a.DoctorId));
        Assert.DoesNotContain(apptIndex.Appointments, a => a.Id == doc2Today.Id || a.Id == doc2Upcoming.Id);
    }

    [Fact]
    public async Task Doctor_CanStartCompleteAndMarkNoShow_OnOwnAppointments_AndSeePatientContactAndReason()
    {
        var doc1User = (await _doctorAccountService.CreateAsync(1, "clara.reyes@clinic.example", "Doctor#Pass1")).User!;
        var doc1Principal = MakeDoctorPrincipal(doc1User);

        var apptA = SeedAppointment(patientId: 1, doctorId: 1, Today, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Annual wellness check");
        var apptB = SeedAppointment(patientId: 2, doctorId: 1, Today, 10, 0, 10, 30, AppointmentStatus.Confirmed, "Persistent cough");
        await _db.SaveChangesAsync();

        // Staff checks in apptA; advance clock to 10:20 Manila (past 15-min grace for apptB).
        Assert.True((await _appointmentService.CheckInAsync(apptA.Id, actor: "staff@clinic.example (Staff)")).Success);
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 2, 20, 0, TimeSpan.Zero));

        var details = AttachContext(
            new Pages.Appointments.DetailsModel(_appointmentService, _patientService, _clock, _doctorService),
            doc1Principal);

        Assert.IsType<PageResult>(await details.OnGetAsync(apptA.Id));
        Assert.True(details.IsDoctor);
        Assert.True(details.CanStartConsultation);
        Assert.False(details.CanCheckIn);
        Assert.False(details.CanModify);
        Assert.Equal("Liam", details.Appointment.Patient!.FirstName);
        Assert.Equal("liam.carter@example.com", details.Appointment.Patient.Email);
        Assert.Equal("555-0101", details.Appointment.Patient.Phone);
        Assert.Equal("Annual wellness check", details.Appointment.Reason);

        Assert.IsType<RedirectToPageResult>(await details.OnPostStartConsultationAsync(apptA.Id));
        var completeResult = await details.OnPostCompleteAsync(apptA.Id);
        Assert.IsType<RedirectToPageResult>(completeResult);
        var completed = await _db.Appointments.AsNoTracking().Include(a => a.StatusHistory).SingleAsync(a => a.Id == apptA.Id);
        Assert.Equal(AppointmentStatus.Completed, completed.Status);
        Assert.Contains(completed.StatusHistory, h => h.ToStatus == AppointmentStatus.Completed && h.ChangedBy.Contains("(Doctor)"));

        var dashboard = AttachContext(
            new Pages.IndexModel(_appointmentService, _patientService, _doctorService, _staffService, _clock),
            doc1Principal);
        var noShowResult = await dashboard.OnPostMarkNoShowAsync(apptB.Id);
        Assert.IsType<RedirectToPageResult>(noShowResult);
        Assert.Equal(AppointmentStatus.NoShow, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == apptB.Id)).Status);
    }

    [Fact]
    public async Task Doctor_CannotReachOrMutateAnotherDoctorsData_OrPatientProfiles_ByChangingIdInUrlOrForm()
    {
        var doc1User = (await _doctorAccountService.CreateAsync(1, "clara.reyes@clinic.example", "Doctor#Pass1")).User!;
        var doc1Principal = MakeDoctorPrincipal(doc1User);

        var doc1Appt = SeedAppointment(patientId: 1, doctorId: 1, Tomorrow, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Own appointment");
        var doc2Appt = SeedAppointment(patientId: 2, doctorId: 2, Tomorrow, 10, 0, 10, 30, AppointmentStatus.Confirmed, "Other doctor appointment");
        await _db.SaveChangesAsync();

        var details = AttachContext(
            new Pages.Appointments.DetailsModel(_appointmentService, _patientService, _clock, _doctorService),
            doc1Principal);

        // Cannot view or mutate another doctor's appointment via URL/form id.
        Assert.IsType<ForbidResult>(await details.OnGetAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostCompleteAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostMarkNoShowAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostConfirmAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostDeclineAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostCancelAsync(doc2Appt.Id));

        // Cannot cancel, confirm, or decline even their own appointment.
        Assert.IsType<ForbidResult>(await details.OnPostCancelAsync(doc1Appt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostConfirmAsync(doc1Appt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostDeclineAsync(doc1Appt.Id));

        // Cannot mutate another doctor's appointment from /Appointments/Index or Dashboard handlers.
        var apptIndex = AttachContext(
            new Pages.Appointments.IndexModel(_appointmentService, _doctorService, _patientService),
            doc1Principal);
        Assert.IsType<ForbidResult>(await apptIndex.OnPostCompleteAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await apptIndex.OnPostMarkNoShowAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await apptIndex.OnPostCancelAsync(doc1Appt.Id));

        var dashboard = AttachContext(
            new Pages.IndexModel(_appointmentService, _patientService, _doctorService, _staffService, _clock),
            doc1Principal);
        Assert.IsType<ForbidResult>(await dashboard.OnPostCompleteAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await dashboard.OnPostMarkNoShowAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await dashboard.OnPostCancelAsync(doc1Appt.Id));

        // Cannot reschedule appointments or view/edit patient profiles.
        var reschedule = AttachContext(
            new Pages.Appointments.RescheduleModel(_appointmentService, _availabilityService, _patientService, _clock),
            doc1Principal);
        Assert.IsType<ForbidResult>(await reschedule.OnGetAsync(doc1Appt.Id));
        Assert.IsType<ForbidResult>(await reschedule.OnPostAsync(doc1Appt.Id));

        var patientDetails = AttachContext(new Pages.Patients.DetailsModel(_patientService), doc1Principal);
        Assert.IsType<ForbidResult>(await patientDetails.OnGetAsync(1));

        var patientEdit = AttachContext(new Pages.Patients.EditModel(_patientService, _clock), doc1Principal);
        Assert.IsType<ForbidResult>(await patientEdit.OnGetAsync(1));
        Assert.IsType<ForbidResult>(await patientEdit.OnPostAsync(1));

        // Both appointments remained untouched in DB.
        Assert.Equal(AppointmentStatus.Confirmed, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc1Appt.Id)).Status);
        Assert.Equal(AppointmentStatus.Confirmed, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc2Appt.Id)).Status);
    }

    private Appointment SeedAppointment(
        int patientId,
        int doctorId,
        DateOnly date,
        int startH,
        int startM,
        int endH,
        int endM,
        AppointmentStatus status,
        string reason)
    {
        var appt = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = patientId,
            DoctorId = doctorId,
            ClinicServiceId = 1,
            StartTime = date.ToDateTime(new TimeOnly(startH, startM)),
            EndTime = date.ToDateTime(new TimeOnly(endH, endM)),
            Reason = reason,
            Status = status,
            CreatedAt = _clock.UtcNow
        };
        _db.Appointments.Add(appt);
        return appt;
    }

    private static ClaimsPrincipal MakeDoctorPrincipal(IdentityUser user) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Name, user.Email ?? user.UserName ?? "doctor@clinic.example"),
            new Claim(ClaimTypes.Role, Roles.Doctor)
        ], "TestAuth"));

    private static TPage AttachContext<TPage>(TPage page, ClaimsPrincipal user) where TPage : PageModel
    {
        var httpContext = new DefaultHttpContext { User = user };
        page.PageContext = new PageContext { HttpContext = httpContext };
        page.TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider());
        return page;
    }

    private static ServiceProvider BuildSeedProvider(
        Dictionary<string, string?> configValues,
        List<string> warnings)
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        var services = new ServiceCollection();
        services.AddSingleton(conn);
        services.AddSingleton<ILoggerFactory>(new CapturingLoggerFactory(warnings));
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(conn));
        services.AddIdentityCore<IdentityUser>(o => o.User.RequireUniqueEmail = true)
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(FixedUtcNow));
        services.AddSingleton(sp => ClinicClock.Create(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(configValues).Build());

        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        return provider;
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

    private sealed class CapturingLoggerFactory(List<string> warnings) : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider) { }
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(warnings);
        public void Dispose() { }
    }

    private sealed class CapturingLogger(List<string> warnings) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                warnings.Add(formatter(state, exception));
            }
        }
    }
}
