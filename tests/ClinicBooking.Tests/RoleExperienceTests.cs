using System.Reflection;
using System.Security.Claims;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Tests;

public class RoleExperienceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _userManager;
    private readonly StaffService _staffService;
    private readonly PatientService _patientService;
    private readonly DoctorService _doctorService;
    private readonly AppointmentService _appointmentService;
    private readonly ClinicClock _clock;

    public RoleExperienceTests()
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
        services.AddSingleton<TimeProvider>(
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero)));
        services.AddSingleton(sp => ClinicClock.Create(sp.GetRequiredService<TimeProvider>()));
        services.AddScoped<StaffService>();
        services.AddScoped<PatientService>();
        services.AddScoped<DoctorService>();
        services.AddScoped<AvailabilityService>();
        services.AddSingleton<IEmailService, NoOpEmailService>();
        services.AddScoped<AppointmentService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedUsers:AdminPassword"] = "Admin#Pass123",
                ["SeedUsers:StaffPassword"] = "Staff#Pass123",
                ["SeedUsers:PatientPassword"] = "Patient#Pass123"
            })
            .Build());

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();

        IdentitySeeder.SeedAsync(_provider).GetAwaiter().GetResult();

        _userManager = _provider.GetRequiredService<UserManager<IdentityUser>>();
        _staffService = _provider.GetRequiredService<StaffService>();
        _patientService = _provider.GetRequiredService<PatientService>();
        _doctorService = _provider.GetRequiredService<DoctorService>();
        _appointmentService = _provider.GetRequiredService<AppointmentService>();
        _clock = _provider.GetRequiredService<ClinicClock>();
    }

    [Theory]
    [InlineData(typeof(Pages.Staff.IndexModel), Roles.Admin)]
    [InlineData(typeof(Pages.Staff.CreateModel), Roles.Admin)]
    [InlineData(typeof(Pages.Account.ProfileModel), Roles.Patient)]
    public void RolePages_HaveExpectedAuthorizeRoles(Type pageModelType, string expectedRoles)
    {
        var attr = pageModelType.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(expectedRoles, attr.Roles);
    }

    [Fact]
    public async Task StaffService_CreatesDeactivatesAndReactivatesStaff_AndProtectsAdmin()
    {
        var created = await _staffService.CreateAsync("frontdesk@clinic.example", "FrontDesk#1");
        Assert.True(created.Success);
        Assert.NotNull(created.User);
        Assert.True(await _userManager.IsInRoleAsync(created.User, Roles.Staff));

        var admin = await _userManager.FindByEmailAsync(IdentitySeeder.DemoAdminEmail);
        Assert.NotNull(admin);

        // Cannot deactivate Admin account via StaffService
        var adminDeactivate = await _staffService.DeactivateAsync(admin.Id, "other-admin");
        Assert.False(adminDeactivate.Success);

        // Deactivate new staff account
        var deactivated = await _staffService.DeactivateAsync(created.User.Id, admin.Id);
        Assert.True(deactivated.Success);

        var reloaded = await _userManager.FindByIdAsync(created.User.Id);
        Assert.NotNull(reloaded);
        Assert.True(await _userManager.IsLockedOutAsync(reloaded));

        var listAfterDeactivate = await _staffService.GetAllAsync();
        Assert.Contains(listAfterDeactivate, s => s.Email == "frontdesk@clinic.example" && !s.IsActive);

        // Reactivate staff account
        var reactivated = await _staffService.ReactivateAsync(created.User.Id);
        Assert.True(reactivated.Success);
        Assert.False(await _userManager.IsLockedOutAsync(reloaded));
    }

    [Fact]
    public async Task PatientDashboard_SplitsUpcomingAndHistoryAppointments()
    {
        var patientUser = new IdentityUser { Id = "user-pat-1", UserName = "liam.carter@example.com", Email = "liam.carter@example.com" };
        _db.Users.Add(patientUser);
        var liam = await _db.Patients.SingleAsync(p => p.Id == 1);
        liam.UserId = patientUser.Id;

        var futureMonday = new DateOnly(2026, 12, 14);
        var pastDay = new DateOnly(2026, 12, 4);
        _db.Appointments.AddRange(
            new Appointment
            {
                BookingReference = AppointmentService.GenerateBookingReference(),
                PatientId = 1,
                DoctorId = 1,
                StartTime = futureMonday.ToDateTime(new TimeOnly(9, 0)),
                EndTime = futureMonday.ToDateTime(new TimeOnly(9, 30)),
                Reason = "Future scheduled",
                Status = AppointmentStatus.Confirmed,
                CreatedAt = _clock.UtcNow
            },
            new Appointment
            {
                BookingReference = AppointmentService.GenerateBookingReference(),
                PatientId = 1,
                DoctorId = 1,
                StartTime = futureMonday.ToDateTime(new TimeOnly(11, 0)),
                EndTime = futureMonday.ToDateTime(new TimeOnly(11, 30)),
                Reason = "Future cancelled",
                Status = AppointmentStatus.Cancelled,
                CreatedAt = _clock.UtcNow
            },
            new Appointment
            {
                BookingReference = AppointmentService.GenerateBookingReference(),
                PatientId = 1,
                DoctorId = 2,
                StartTime = pastDay.ToDateTime(new TimeOnly(10, 0)),
                EndTime = pastDay.ToDateTime(new TimeOnly(10, 30)),
                Reason = "Completed past visit",
                Status = AppointmentStatus.Completed,
                CreatedAt = _clock.UtcNow
            });
        await _db.SaveChangesAsync();

        var index = new Pages.IndexModel(_appointmentService, _patientService, _doctorService, _staffService, _clock)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(ClaimTypes.NameIdentifier, patientUser.Id),
                            new Claim(ClaimTypes.Role, Roles.Patient)
                        ],
                        "TestAuth"))
                }
            }
        };

        await index.OnGetAsync();

        Assert.False(index.IsStaffOrAdmin);
        Assert.NotNull(index.OwnPatient);
        Assert.Single(index.UpcomingAppointments);
        Assert.Equal("Future scheduled", index.UpcomingAppointments[0].Reason);
        Assert.Equal(2, index.HistoryAppointments.Count);
    }

    [Fact]
    public async Task DemoDataSeeder_SeedsDemoPatientAndAppointmentsOnce()
    {
        await DemoDataSeeder.SeedAsync(_provider);
        var firstCount = await _db.Appointments.CountAsync();
        var firstWaitlistCount = await _db.WaitlistEntries.CountAsync();
        var firstDependentCount = await _db.Patients.CountAsync(p => p.GuardianUserId != null);

        // Calling a second time must be idempotent (no duplicate appointments, dependents, or waitlist entries).
        await DemoDataSeeder.SeedAsync(_provider);
        var secondCount = await _db.Appointments.CountAsync();
        var secondWaitlistCount = await _db.WaitlistEntries.CountAsync();
        var secondDependentCount = await _db.Patients.CountAsync(p => p.GuardianUserId != null);

        Assert.Equal(16, firstCount);
        Assert.Equal(firstCount, secondCount);
        Assert.Equal(1, firstWaitlistCount);
        Assert.Equal(firstWaitlistCount, secondWaitlistCount);
        Assert.Equal(1, firstDependentCount);
        Assert.Equal(firstDependentCount, secondDependentCount);

        var demoPatientUser = await _userManager.FindByEmailAsync(DemoDataSeeder.DemoPatientEmail);
        Assert.NotNull(demoPatientUser);
        Assert.True(await _userManager.IsInRoleAsync(demoPatientUser, Roles.Patient));

        var liam = await _db.Patients.AsNoTracking().SingleAsync(p => p.Id == 1);
        Assert.Equal(demoPatientUser.Id, liam.UserId);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class NoOpEmailService : IEmailService
    {
        public Task SendAsync(string toEmail, string toName, string subject, string body, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
