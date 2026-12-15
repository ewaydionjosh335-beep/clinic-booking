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

namespace ClinicBooking.Tests;

public class DoctorProfilesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly FakeTimeProvider _timeProvider;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly DoctorService _doctorService;
    private readonly DoctorAccountService _doctorAccountService;
    private readonly ScheduleService _scheduleService;
    private readonly AvailabilityService _availabilityService;
    private readonly DoctorDirectoryService _directoryService;
    private readonly PatientService _patientService;
    private readonly ClinicServiceCatalog _serviceCatalog;
    private readonly AppointmentService _appointmentService;

    // 2026-12-14 08:00 Asia/Manila (00:00 UTC), Monday.
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);

    public DoctorProfilesTests()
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
        services.AddScoped<ClinicServiceCatalog>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<DoctorDirectoryService>();
        services.AddSingleton<IEmailService, NullEmailService>();
        services.AddScoped<AppointmentService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();

        IdentitySeeder.SeedAsync(_provider).GetAwaiter().GetResult();

        _clock = _provider.GetRequiredService<ClinicClock>();
        _doctorService = _provider.GetRequiredService<DoctorService>();
        _doctorAccountService = _provider.GetRequiredService<DoctorAccountService>();
        _scheduleService = _provider.GetRequiredService<ScheduleService>();
        _availabilityService = _provider.GetRequiredService<AvailabilityService>();
        _directoryService = _provider.GetRequiredService<DoctorDirectoryService>();
        _patientService = _provider.GetRequiredService<PatientService>();
        _serviceCatalog = _provider.GetRequiredService<ClinicServiceCatalog>();
        _appointmentService = _provider.GetRequiredService<AppointmentService>();
    }

    [Fact]
    public void DoctorService_GetInitials_AndParseLanguages_HandleEdgeCases()
    {
        Assert.Equal("CR", DoctorService.GetInitials("Dr. Clara Reyes"));
        Assert.Equal("MC", DoctorService.GetInitials("Dr Marcus Chen"));
        Assert.Equal("HP", DoctorService.GetInitials("Hannah Patel"));
        Assert.Equal("RE", DoctorService.GetInitials("Reyes"));
        Assert.Equal("DR", DoctorService.GetInitials("   "));

        var parsed = DoctorService.ParseLanguages("English, Filipino; english / Cebuano, ");
        Assert.Equal(["English", "Filipino", "Cebuano"], parsed);
        Assert.Equal("English, Filipino, Cebuano", DoctorService.NormalizeLanguages("English, Filipino; english / Cebuano"));
        Assert.Null(DoctorService.NormalizeLanguages("   , ; "));
    }

    [Fact]
    public async Task DirectoryFilters_MatchNameSpecialtyLanguage_AndExcludeInactiveDoctors()
    {
        var doc1 = await _db.Doctors.SingleAsync(d => d.Id == 1);
        doc1.LanguagesSpoken = "English, Filipino";
        doc1.ConsultationFeePhp = 800m;

        var doc2 = await _db.Doctors.SingleAsync(d => d.Id == 2);
        doc2.LanguagesSpoken = "English, Mandarin";
        doc2.ConsultationFeePhp = 1000m;

        var doc3 = await _db.Doctors.SingleAsync(d => d.Id == 3);
        doc3.LanguagesSpoken = "English, Hindi";
        doc3.IsActive = false; // Inactive: must never appear in results or filter options.
        await _db.SaveChangesAsync();

        var all = await _directoryService.SearchAsync(new DoctorDirectoryQuery());
        Assert.Equal(2, all.TotalCount);
        Assert.DoesNotContain(all.Items, c => c.Doctor.Id == 3);
        Assert.DoesNotContain("Dermatology", all.AvailableSpecialties);
        Assert.DoesNotContain("Hindi", all.AvailableLanguages);

        var byName = await _directoryService.SearchAsync(new DoctorDirectoryQuery(Name: "marcus"));
        Assert.Equal([2], byName.Items.Select(c => c.Doctor.Id).ToList());

        var bySpecialty = await _directoryService.SearchAsync(new DoctorDirectoryQuery(Specialty: "Family Medicine"));
        Assert.Equal([1], bySpecialty.Items.Select(c => c.Doctor.Id).ToList());

        var byLanguage = await _directoryService.SearchAsync(new DoctorDirectoryQuery(Language: "mandarin"));
        Assert.Equal([2], byLanguage.Items.Select(c => c.Doctor.Id).ToList());

        var combinedEmpty = await _directoryService.SearchAsync(new DoctorDirectoryQuery(
            Specialty: "Family Medicine",
            Language: "Mandarin"));
        Assert.Empty(combinedEmpty.Items);
        Assert.Equal(0, combinedEmpty.TotalCount);
    }

    [Fact]
    public async Task Directory_NextAvailableSlot_RespectsNoticeScheduleBookingsLeave_And7DayFilter()
    {
        // Now is Monday 2026-12-14 08:00 Manila. Default minimum notice is 120 min (earliest slot 10:00).
        // Shortest active service is Follow-up Visit (15 min).

        // Block Doctor 1 from 10:00 to 10:30 today so next available slot is 10:30 today.
        _db.Appointments.Add(new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = Today.ToDateTime(new TimeOnly(10, 0)),
            EndTime = Today.ToDateTime(new TimeOnly(10, 30)),
            Reason = "Booked slot",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = _clock.UtcNow
        });

        // Put Doctor 2 on leave for 8 days (Mon Dec 14 through Mon Dec 21) -> first opening Tue Dec 22 08:00 (outside 7 days).
        _db.DoctorLeaves.Add(new DoctorLeave
        {
            DoctorId = 2,
            StartDate = Today,
            EndDate = Today.AddDays(7),
            Reason = "Conference"
        });

        // Put Doctor 3 on leave today only -> first opening Tue Dec 15 08:00 (inside 7 days).
        _db.DoctorLeaves.Add(new DoctorLeave
        {
            DoctorId = 3,
            StartDate = Today,
            EndDate = Today,
            Reason = "Personal day"
        });
        await _db.SaveChangesAsync();

        var allResult = await _directoryService.SearchAsync(new DoctorDirectoryQuery());
        var doc1Card = Assert.Single(allResult.Items, c => c.Doctor.Id == 1);
        var doc2Card = Assert.Single(allResult.Items, c => c.Doctor.Id == 2);
        var doc3Card = Assert.Single(allResult.Items, c => c.Doctor.Id == 3);

        Assert.NotNull(doc1Card.NextAvailableSlot);
        Assert.Equal(Today.ToDateTime(new TimeOnly(10, 30)), doc1Card.NextAvailableSlot.Start);
        Assert.True(doc1Card.HasOpeningInNext7Days);

        Assert.NotNull(doc2Card.NextAvailableSlot);
        Assert.Equal(Today.AddDays(8).ToDateTime(new TimeOnly(8, 0)), doc2Card.NextAvailableSlot.Start);
        Assert.False(doc2Card.HasOpeningInNext7Days);

        Assert.NotNull(doc3Card.NextAvailableSlot);
        Assert.Equal(Today.AddDays(1).ToDateTime(new TimeOnly(8, 0)), doc3Card.NextAvailableSlot.Start);
        Assert.True(doc3Card.HasOpeningInNext7Days);

        // Filter to doctors with openings in the next 7 days -> excludes Doctor 2.
        var sevenDayResult = await _directoryService.SearchAsync(new DoctorDirectoryQuery(OpeningsNext7Days: true));
        Assert.Equal(2, sevenDayResult.TotalCount);
        Assert.Contains(sevenDayResult.Items, c => c.Doctor.Id == 1);
        Assert.Contains(sevenDayResult.Items, c => c.Doctor.Id == 3);
        Assert.DoesNotContain(sevenDayResult.Items, c => c.Doctor.Id == 2);
    }

    [Fact]
    public async Task Directory_LimitsNextAvailableComputation_ToCurrentPageDoctors()
    {
        // Add a 4th active doctor so pageSize = 2 produces 2 pages.
        await _doctorService.CreateAsync(new Doctor
        {
            FullName = "Dr. Mateo Santos",
            Specialization = "Cardiology",
            Email = "mateo.santos@clinic.example",
            IsActive = true,
            AcceptingNewPatients = true
        });

        var page1 = await _directoryService.SearchAsync(new DoctorDirectoryQuery(Page: 1, PageSize: 2));
        Assert.Equal(4, page1.TotalCount);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(2, page1.NextSlotEvaluatedDoctorCount);

        var page2 = await _directoryService.SearchAsync(new DoctorDirectoryQuery(Page: 2, PageSize: 2));
        Assert.Equal(2, page2.Items.Count);
        Assert.Equal(2, page2.NextSlotEvaluatedDoctorCount);
        Assert.Empty(page1.Items.Select(i => i.Doctor.Id).Intersect(page2.Items.Select(i => i.Doctor.Id)));
    }

    [Fact]
    public void DoctorProfilePages_HaveExpectedAuthorizationAttributes()
    {
        var directoryAuth = typeof(Pages.Doctors.DirectoryModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(directoryAuth);
        Assert.Null(directoryAuth.Roles); // Any authenticated role.

        var profileAuth = typeof(Pages.Doctors.ProfileModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(profileAuth);
        Assert.Null(profileAuth.Roles); // Any authenticated role.

        var myProfileAuth = typeof(Pages.Doctors.MyProfileModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(myProfileAuth);
        Assert.Equal(Roles.Doctor, myProfileAuth.Roles);

        var adminEditAuth = typeof(Pages.Doctors.EditModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(adminEditAuth);
        Assert.Equal(Roles.Admin, adminEditAuth.Roles);
    }

    [Fact]
    public async Task AdminEdit_UpdatesAllProfileFields_AndIgnoresTamperedPostedId()
    {
        var adminPrincipal = MakePrincipal("admin-1", "admin@clinic.example", Roles.Admin);
        var editPage = AttachContext(new Pages.Doctors.EditModel(_doctorService), adminPrincipal);

        editPage.Doctor = new Doctor
        {
            Id = 2, // Tampered posted form ID; route id is 1!
            FullName = "Dr. Clara Reyes-Updated",
            Specialization = "Internal Medicine",
            Email = "clara.updated@clinic.example",
            IsActive = true,
            Bio = "Board-certified physician focusing on preventive care.",
            LanguagesSpoken = "English, Filipino, Spanish",
            ConsultationFeePhp = 1250.50m,
            AcceptingNewPatients = false
        };

        var result = await editPage.OnPostAsync(1);
        Assert.IsType<RedirectToPageResult>(result);

        var doc1 = await _db.Doctors.AsNoTracking().SingleAsync(d => d.Id == 1);
        var doc2 = await _db.Doctors.AsNoTracking().SingleAsync(d => d.Id == 2);

        Assert.Equal("Dr. Clara Reyes-Updated", doc1.FullName);
        Assert.Equal("Internal Medicine", doc1.Specialization);
        Assert.Equal("clara.updated@clinic.example", doc1.Email);
        Assert.Equal("Board-certified physician focusing on preventive care.", doc1.Bio);
        Assert.Equal("English, Filipino, Spanish", doc1.LanguagesSpoken);
        Assert.Equal(1250.50m, doc1.ConsultationFeePhp);
        Assert.False(doc1.AcceptingNewPatients);

        // Doctor 2 was not touched despite tampered posted Doctor.Id = 2.
        Assert.Equal("Dr. Marcus Chen", doc2.FullName);
        Assert.Null(doc2.Bio);
        Assert.True(doc2.AcceptingNewPatients);
    }

    [Fact]
    public async Task DoctorSelfEdit_UpdatesOnlyOwnAllowedFields_AndBlocksUnlinkedDoctor()
    {
        var doc1 = await _db.Doctors.SingleAsync(d => d.Id == 1);
        doc1.ConsultationFeePhp = 900m;
        await _db.SaveChangesAsync();

        var doc1User = (await _doctorAccountService.CreateAsync(1, "clara.reyes@clinic.example", "Doctor#Pass1")).User!;
        var doc1Principal = MakePrincipal(doc1User.Id, doc1User.Email!, Roles.Doctor);

        var myProfile = AttachContext(new Pages.Doctors.MyProfileModel(_doctorService), doc1Principal);
        Assert.IsType<PageResult>(await myProfile.OnGetAsync());
        Assert.Equal(1, myProfile.OwnDoctor!.Id);

        myProfile.Input = new Pages.Doctors.MyProfileModel.SelfProfileInput
        {
            Bio = "Family doctor with 10 years of community clinic experience.",
            LanguagesSpoken = "English, Tagalog, English",
            AcceptingNewPatients = false
        };

        var postResult = await myProfile.OnPostAsync();
        Assert.IsType<RedirectToPageResult>(postResult);

        var savedDoc1 = await _db.Doctors.AsNoTracking().SingleAsync(d => d.Id == 1);
        var savedDoc2 = await _db.Doctors.AsNoTracking().SingleAsync(d => d.Id == 2);

        Assert.Equal("Family doctor with 10 years of community clinic experience.", savedDoc1.Bio);
        Assert.Equal("English, Tagalog", savedDoc1.LanguagesSpoken);
        Assert.False(savedDoc1.AcceptingNewPatients);

        // Admin-managed fields stayed unchanged.
        Assert.Equal("Dr. Clara Reyes", savedDoc1.FullName);
        Assert.Equal("Family Medicine", savedDoc1.Specialization);
        Assert.Equal("clara.reyes@clinic.example", savedDoc1.Email);
        Assert.Equal(900m, savedDoc1.ConsultationFeePhp);
        Assert.True(savedDoc1.IsActive);

        // Other doctor untouched.
        Assert.Null(savedDoc2.Bio);
        Assert.True(savedDoc2.AcceptingNewPatients);

        // Unlinked Doctor account cannot POST profile edits.
        var unlinkedDoctor = MakePrincipal("unlinked-doc", "unlinked@clinic.example", Roles.Doctor);
        var unlinkedPage = AttachContext(new Pages.Doctors.MyProfileModel(_doctorService), unlinkedDoctor);
        Assert.IsType<PageResult>(await unlinkedPage.OnGetAsync());
        Assert.Null(unlinkedPage.OwnDoctor);
        Assert.IsType<ForbidResult>(await unlinkedPage.OnPostAsync());
    }

    [Fact]
    public async Task ProfileValidation_RejectsTooLongBio_AndNegativeFee()
    {
        var doc1User = (await _doctorAccountService.CreateAsync(1, "clara.reyes@clinic.example", "Doctor#Pass1")).User!;

        var longBio = new string('a', DoctorService.MaxBioLength + 1);
        var selfResult = await _doctorService.UpdateSelfProfileAsync(
            doc1User.Id,
            new DoctorSelfProfileInput(longBio, "English", true));
        Assert.False(selfResult.Success);
        Assert.Contains("600", selfResult.Error);

        var doc1 = await _doctorService.GetByIdAsync(1);
        Assert.NotNull(doc1);
        doc1.ConsultationFeePhp = -50m;
        var adminResult = await _doctorService.UpdateAdminAsync(doc1);
        Assert.False(adminResult.Success);
        Assert.Contains("Consultation fee", adminResult.Error);
    }

    [Fact]
    public async Task ProfilePage_HidesInactiveDoctorFromPatients_AndBookingPreselectsDoctor()
    {
        var doc3 = await _db.Doctors.SingleAsync(d => d.Id == 3);
        doc3.IsActive = false;
        await _db.SaveChangesAsync();

        // Link Patient 1 to a test user for booking preselection test.
        _db.Users.Add(new IdentityUser { Id = "pat-1", UserName = "liam.carter@example.com", Email = "liam.carter@example.com" });
        var p1 = await _db.Patients.SingleAsync(p => p.Id == 1);
        p1.UserId = "pat-1";
        await _db.SaveChangesAsync();

        var patientPrincipal = MakePrincipal("pat-1", "liam.carter@example.com", Roles.Patient);
        var staffPrincipal = MakePrincipal("staff-1", "staff@clinic.example", Roles.Staff);

        var patientProfile = AttachContext(new Pages.Doctors.ProfileModel(_directoryService, _scheduleService), patientPrincipal);
        Assert.IsType<NotFoundResult>(await patientProfile.OnGetAsync(3));
        Assert.IsType<PageResult>(await patientProfile.OnGetAsync(2));
        Assert.True(patientProfile.CanBook);
        Assert.False(patientProfile.CanEditOwnProfile);
        Assert.False(patientProfile.CanEditFullProfile);

        var staffProfile = AttachContext(new Pages.Doctors.ProfileModel(_directoryService, _scheduleService), staffPrincipal);
        Assert.IsType<PageResult>(await staffProfile.OnGetAsync(3));
        Assert.False(staffProfile.CanBook); // Inactive doctor cannot be booked.

        // "Book with this doctor" navigates to /Appointments/Create?doctorId=2 and preselects Doctor 2.
        var createPage = AttachContext(
            new Pages.Appointments.CreateModel(
                _appointmentService, _availabilityService, _patientService, _doctorService, _serviceCatalog, _clock),
            patientPrincipal);
        Assert.IsType<PageResult>(await createPage.OnGetAsync(doctorId: 2));
        Assert.Equal(2, createPage.PatientBooking.DoctorId);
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
