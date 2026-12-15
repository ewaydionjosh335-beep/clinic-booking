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

public class FeedbackTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly FakeTimeProvider _timeProvider;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly RecordingEmailService _emailService;
    private readonly NotificationService _notificationService;
    private readonly AppointmentService _appointmentService;
    private readonly FeedbackService _feedbackService;
    private readonly PatientService _patientService;
    private readonly DoctorService _doctorService;
    private readonly DoctorAccountService _doctorAccountService;
    private readonly DoctorDirectoryService _directoryService;
    private readonly ReportService _reportService;

    // 2026-12-14 09:00 Asia/Manila (01:00 UTC), Monday.
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 14, 1, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);

    public FeedbackTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _emailService = new RecordingEmailService();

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
        services.AddSingleton<IEmailService>(_emailService);
        services.AddScoped<NotificationService>();
        services.AddScoped<StaffService>();
        services.AddScoped<DoctorService>();
        services.AddScoped<DoctorAccountService>();
        services.AddScoped<PatientService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<FeedbackService>();
        services.AddScoped<DoctorDirectoryService>();
        services.AddScoped<ReportService>();
        services.AddScoped<AppointmentService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();

        IdentitySeeder.SeedAsync(_provider).GetAwaiter().GetResult();

        // Link Patient 1 (Liam) and Patient 2 (Maya) to Identity users, and add a dependent under Liam.
        _db.Users.AddRange(
            new IdentityUser { Id = "user-p1", UserName = "liam.carter@example.com", Email = "liam.carter@example.com" },
            new IdentityUser { Id = "user-p2", UserName = "maya.brooks@example.com", Email = "maya.brooks@example.com" });
        _db.SaveChanges();

        var p1 = _db.Patients.Single(p => p.Id == 1);
        var p2 = _db.Patients.Single(p => p.Id == 2);
        p1.UserId = "user-p1";
        p2.UserId = "user-p2";
        _db.Patients.Add(new Patient
        {
            FirstName = "Leo",
            LastName = "Carter",
            Email = "liam.carter@example.com",
            Phone = "555-0101",
            DateOfBirth = new DateOnly(2018, 5, 10),
            GuardianUserId = "user-p1",
            Relationship = "Child",
            CreatedAt = FixedUtcNow.UtcDateTime
        });
        _db.SaveChanges();

        _clock = _provider.GetRequiredService<ClinicClock>();
        _notificationService = _provider.GetRequiredService<NotificationService>();
        _appointmentService = _provider.GetRequiredService<AppointmentService>();
        _feedbackService = _provider.GetRequiredService<FeedbackService>();
        _patientService = _provider.GetRequiredService<PatientService>();
        _doctorService = _provider.GetRequiredService<DoctorService>();
        _doctorAccountService = _provider.GetRequiredService<DoctorAccountService>();
        _directoryService = _provider.GetRequiredService<DoctorDirectoryService>();
        _reportService = _provider.GetRequiredService<ReportService>();
    }

    [Fact]
    public async Task FeedbackSubmission_AllowsOnlyPatientOrGuardian_OnCompletedVisit_AndBlocksEveryoneElse()
    {
        var dependent = await _db.Patients.SingleAsync(p => p.GuardianUserId == "user-p1");
        var doc1User = (await _doctorAccountService.CreateAsync(1, "clara.reyes@clinic.example", "Doctor#Pass1")).User!;

        var confirmedAppt = SeedAppointment(patientId: 1, doctorId: 1, Today, 9, 0, AppointmentStatus.Confirmed);
        var completedOwn = SeedAppointment(patientId: 1, doctorId: 1, Today, 10, 0, AppointmentStatus.Completed);
        var completedDependent = SeedAppointment(patientId: dependent.Id, doctorId: 2, Today, 11, 0, AppointmentStatus.Completed);
        await _db.SaveChangesAsync();

        // Non-completed appointment rejected even for its own patient.
        var notCompleted = await _feedbackService.SubmitAsync(confirmedAppt.Id, "user-p1", 5, "Too early");
        Assert.False(notCompleted.Success);
        Assert.False(notCompleted.Forbidden);

        // Other patient forbidden in service and page handler.
        var otherPatient = await _feedbackService.SubmitAsync(completedOwn.Id, "user-p2", 4, "Not my visit");
        Assert.False(otherPatient.Success);
        Assert.True(otherPatient.Forbidden);

        // Staff, Admin, and Doctor forbidden on page handler.
        foreach (var (uid, role) in new[]
        {
            ("staff-1", Roles.Staff),
            ("admin-1", Roles.Admin),
            (doc1User.Id, Roles.Doctor),
            ("user-p2", Roles.Patient)
        })
        {
            var page = AttachContext(
                new Pages.Appointments.DetailsModel(
                    _appointmentService, _patientService, _clock, _doctorService, feedbackService: _feedbackService),
                MakePrincipal(uid, $"{role.ToLowerInvariant()}@clinic.example", role));
            page.FeedbackRating = 5;
            page.FeedbackComment = "Unauthorized attempt";

            var result = await page.OnPostSubmitFeedbackAsync(completedOwn.Id);
            Assert.IsType<ForbidResult>(result);
        }

        // Own patient succeeds.
        var ownResult = await _feedbackService.SubmitAsync(completedOwn.Id, "user-p1", 5, "Very attentive doctor.");
        Assert.True(ownResult.Success);
        Assert.NotNull(ownResult.Feedback);
        Assert.Equal(5, ownResult.Feedback.Rating);

        // Guardian succeeds for dependent's completed visit.
        var guardianResult = await _feedbackService.SubmitAsync(completedDependent.Id, "user-p1", 4, "Great with kids.");
        Assert.True(guardianResult.Success);
        Assert.NotNull(guardianResult.Feedback);
        Assert.Equal("user-p1", guardianResult.Feedback.SubmittedByUserId);
    }

    [Fact]
    public async Task FeedbackSubmission_Enforces14DayWindow_OnePerAppointment_AndFieldLimits()
    {
        var completed1 = SeedAppointment(patientId: 1, doctorId: 1, Today, 9, 0, AppointmentStatus.Completed);
        var completed2 = SeedAppointment(patientId: 1, doctorId: 2, Today, 10, 0, AppointmentStatus.Completed);
        await _db.SaveChangesAsync();

        // Validation: rating out of range & comment > 500 chars.
        Assert.False((await _feedbackService.SubmitAsync(completed1.Id, "user-p1", 0, "Bad rating")).Success);
        Assert.False((await _feedbackService.SubmitAsync(completed1.Id, "user-p1", 6, "Bad rating")).Success);
        Assert.False((await _feedbackService.SubmitAsync(completed1.Id, "user-p1", 5, new string('x', 501))).Success);

        // At 14 days exactly -> still allowed.
        var atBoundary = _clock.Now.AddDays(14);
        var first = await _feedbackService.SubmitAsync(completed1.Id, "user-p1", 5, null, now: atBoundary);
        Assert.True(first.Success);
        Assert.Null(first.Feedback!.Comment);

        // Duplicate submission for the same appointment -> rejected.
        var duplicate = await _feedbackService.SubmitAsync(completed1.Id, "user-p1", 3, "Second try", now: atBoundary);
        Assert.False(duplicate.Success);
        Assert.Contains("already been submitted", duplicate.Error);

        // Past 14 days (14 days + 1 minute) -> rejected.
        var expiredTime = _clock.Now.AddDays(14).AddMinutes(1);
        var eligibility = await _feedbackService.GetEligibilityAsync(completed2.Id, "user-p1", now: expiredTime);
        Assert.False(eligibility.CanSubmit);
        Assert.True(eligibility.WindowExpired);

        var expiredSubmit = await _feedbackService.SubmitAsync(completed2.Id, "user-p1", 4, "Late review", now: expiredTime);
        Assert.False(expiredSubmit.Success);
        Assert.Contains("14 days", expiredSubmit.Error);
    }

    [Fact]
    public async Task CompleteAppointment_SendsFeedbackNotification_AndDoesNotBlockWhenEmailFails()
    {
        var dependent = await _db.Patients.SingleAsync(p => p.GuardianUserId == "user-p1");
        var appt1 = SeedAppointment(patientId: 1, doctorId: 1, Today, 9, 0, AppointmentStatus.InConsultation);
        var appt2 = SeedAppointment(patientId: dependent.Id, doctorId: 2, Today, 10, 0, AppointmentStatus.InConsultation);
        await _db.SaveChangesAsync();

        // Normal completion sends feedback request email.
        var complete1 = await _appointmentService.CompleteAsync(appt1.Id, actor: "dr@clinic.example (Doctor)");
        Assert.True(complete1.Success);
        var sent = Assert.Single(_emailService.SentMessages);
        Assert.Equal("liam.carter@example.com", sent.ToEmail);
        Assert.Contains("Feedback", sent.Subject, StringComparison.OrdinalIgnoreCase);

        var saved1 = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appt1.Id);
        Assert.Equal(AppointmentStatus.Completed, saved1.Status);
        Assert.NotNull(saved1.CompletedAtUtc);

        // Email failure must never block completion.
        _emailService.ShouldThrow = true;
        var complete2 = await _appointmentService.CompleteAsync(appt2.Id, actor: "dr@clinic.example (Doctor)");
        Assert.True(complete2.Success);
        var saved2 = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appt2.Id);
        Assert.Equal(AppointmentStatus.Completed, saved2.Status);
    }

    [Fact]
    public async Task DoctorProfile_ShowsNewUntil3Reviews_AndHiddenCommentsAreExcludedAndLogged()
    {
        var a1 = SeedAppointment(1, 1, Today, 9, 0, AppointmentStatus.Completed);
        var a2 = SeedAppointment(2, 1, Today, 10, 0, AppointmentStatus.Completed);
        var a3 = SeedAppointment(1, 1, Today, 11, 0, AppointmentStatus.Completed);
        await _db.SaveChangesAsync();

        Assert.True((await _feedbackService.SubmitAsync(a1.Id, "user-p1", 5, "Excellent care.")).Success);
        Assert.True((await _feedbackService.SubmitAsync(a2.Id, "user-p2", 4, "Very clear explanation.")).Success);

        // 2 reviews -> still "New", no displayed average yet.
        var summary2 = await _feedbackService.GetDoctorRatingSummaryAsync(1);
        Assert.Equal(2, summary2.ReviewCount);
        Assert.True(summary2.IsNew);
        Assert.Null(summary2.DisplayAverage);

        // 3rd review -> average appears ((5 + 4 + 3) / 3 = 4.0).
        var f3 = await _feedbackService.SubmitAsync(a3.Id, "user-p1", 3, "Inappropriate spam comment");
        Assert.True(f3.Success);

        var summary3 = await _feedbackService.GetDoctorRatingSummaryAsync(1);
        Assert.Equal(3, summary3.ReviewCount);
        Assert.False(summary3.IsNew);
        Assert.Equal(4.0, summary3.DisplayAverage);

        // Moderation requires a reason.
        var emptyReason = await _feedbackService.SetCommentHiddenAsync(f3.Feedback!.Id, hide: true, "   ", "admin@clinic.example (Admin)");
        Assert.False(emptyReason.Success);

        // Hide comment with reason -> excluded from public visible comments and doctor dashboard comment text, and recorded in log.
        var hideResult = await _feedbackService.SetCommentHiddenAsync(
            f3.Feedback.Id,
            hide: true,
            "Contains spam content",
            "admin@clinic.example (Admin)");
        Assert.True(hideResult.Success);

        var publicComments = await _feedbackService.GetRecentVisibleCommentsForDoctorAsync(1);
        Assert.Equal(2, publicComments.Count);
        Assert.DoesNotContain(publicComments, c => c.Comment.Contains("spam", StringComparison.OrdinalIgnoreCase));

        var doctorDashItems = await _feedbackService.GetDoctorDashboardFeedbackAsync(1);
        var hiddenDashItem = Assert.Single(doctorDashItems, i => i.Id == f3.Feedback.Id);
        Assert.True(hiddenDashItem.IsHidden);
        Assert.Null(hiddenDashItem.VisibleComment);

        // Unhide with reason -> restored to public comments, both changes recorded.
        var unhideResult = await _feedbackService.SetCommentHiddenAsync(
            f3.Feedback.Id,
            hide: false,
            "Verified false positive",
            "admin@clinic.example (Admin)");
        Assert.True(unhideResult.Success);

        var restoredComments = await _feedbackService.GetRecentVisibleCommentsForDoctorAsync(1);
        Assert.Equal(3, restoredComments.Count);

        var logs = await _db.FeedbackModerationLogs
            .AsNoTracking()
            .Where(l => l.FeedbackId == f3.Feedback.Id)
            .OrderBy(l => l.Id)
            .ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.Equal("Hidden", logs[0].Action);
        Assert.Equal("Contains spam content", logs[0].Reason);
        Assert.Equal("Unhidden", logs[1].Action);
        Assert.Equal("Verified false positive", logs[1].Reason);

        // Admin moderation page requires Admin role (doctors cannot edit or delete feedback).
        var attr = typeof(Pages.Feedback.IndexModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(Roles.Admin, attr.Roles);
    }

    [Fact]
    public async Task DirectoryAndReports_SupportAverageRatingCard_RatingFilter_AndRatingSort()
    {
        // Doctor 1: 3 reviews -> avg 4.7 (5, 5, 4)
        // Doctor 2: 3 reviews -> avg 3.0 (3, 3, 3)
        // Doctor 3: 1 review -> avg 5.0 in reports, "New" in directory (< 3 reviews)
        var d1a = SeedAppointment(1, 1, Today, 8, 0, AppointmentStatus.Completed);
        var d1b = SeedAppointment(2, 1, Today, 9, 0, AppointmentStatus.Completed);
        var d1c = SeedAppointment(1, 1, Today, 10, 0, AppointmentStatus.Completed);
        var d2a = SeedAppointment(1, 2, Today, 11, 0, AppointmentStatus.Completed);
        var d2b = SeedAppointment(2, 2, Today, 13, 0, AppointmentStatus.Completed);
        var d2c = SeedAppointment(1, 2, Today, 14, 0, AppointmentStatus.Completed);
        var d3a = SeedAppointment(1, 3, Today, 15, 0, AppointmentStatus.Completed);
        await _db.SaveChangesAsync();

        await _feedbackService.SubmitAsync(d1a.Id, "user-p1", 5, "Great");
        await _feedbackService.SubmitAsync(d1b.Id, "user-p2", 5, "Great");
        await _feedbackService.SubmitAsync(d1c.Id, "user-p1", 4, "Good");
        await _feedbackService.SubmitAsync(d2a.Id, "user-p1", 3, "Okay");
        await _feedbackService.SubmitAsync(d2b.Id, "user-p2", 3, "Okay");
        await _feedbackService.SubmitAsync(d2c.Id, "user-p1", 3, "Okay");
        await _feedbackService.SubmitAsync(d3a.Id, "user-p1", 5, "Secret comment with Liam Carter");

        // Directory: MinRating=4 includes only Doctor 1 (Doctor 3 is "New" with < 3 reviews, Doctor 2 is 3.0).
        var dirFiltered = await _directoryService.SearchAsync(new DoctorDirectoryQuery(MinRating: 4));
        Assert.Equal([1], dirFiltered.Items.Select(i => i.Doctor.Id).ToList());

        // Directory: SortBy rating_desc puts Doctor 1 (4.7), then Doctor 2 (3.0), then Doctor 3 ("New").
        var dirSortedDesc = await _directoryService.SearchAsync(new DoctorDirectoryQuery(SortBy: "rating_desc"));
        Assert.Equal([1, 2, 3], dirSortedDesc.Items.Select(i => i.Doctor.Id).ToList());

        // Directory: SortBy rating_asc puts Doctor 2 (3.0), then Doctor 1 (4.7), then Doctor 3 ("New").
        var dirSortedAsc = await _directoryService.SearchAsync(new DoctorDirectoryQuery(SortBy: "rating_asc"));
        Assert.Equal([2, 1, 3], dirSortedAsc.Items.Select(i => i.Doctor.Id).ToList());

        // Admin Reports: clinic average across 7 reviews = (5+5+4+3+3+3+5)/7 = 28/7 = 4.0.
        var reportAll = await _reportService.GetReportAsync(Today, Today, doctorSort: "rating_desc");
        Assert.Equal(7, reportAll.FeedbackCount);
        Assert.Equal(4.0, reportAll.AverageRating);
        Assert.Equal([3, 1, 2], reportAll.DoctorUtilization.Select(d => d.DoctorId).ToList());

        // Admin Reports: MinRating=4 filters doctors to Doctor 3 (5.0) and Doctor 1 (4.7).
        var reportMin4 = await _reportService.GetReportAsync(Today, Today, minRating: 4, doctorSort: "rating_asc");
        Assert.Equal([1, 3], reportMin4.DoctorUtilization.Select(d => d.DoctorId).ToList());

        // CSV includes aggregate rating metrics and NEVER leaks patient PII or comment text.
        var csv = _reportService.BuildSummaryCsv(reportAll);
        Assert.Contains("Summary,Feedback Reviews,7", csv);
        Assert.Contains("Summary,Average Rating,4.0", csv);
        Assert.DoesNotContain("Liam Carter", csv);
        Assert.DoesNotContain("Secret comment", csv);
    }

    private Appointment SeedAppointment(
        int patientId,
        int doctorId,
        DateOnly date,
        int startHour,
        int startMinute,
        AppointmentStatus status)
    {
        var start = date.ToDateTime(new TimeOnly(startHour, startMinute));
        var appt = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = patientId,
            DoctorId = doctorId,
            ClinicServiceId = 1,
            StartTime = start,
            EndTime = start.AddMinutes(30),
            Reason = "Routine checkup",
            Status = status,
            CreatedAt = _clock.UtcNow,
            CompletedAtUtc = status == AppointmentStatus.Completed ? _clock.UtcNow : null
        };
        _db.Appointments.Add(appt);
        return appt;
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

    private sealed class RecordingEmailService : IEmailService
    {
        public bool ShouldThrow { get; set; }
        public List<(string ToEmail, string ToName, string Subject, string Body)> SentMessages { get; } = [];

        public Task SendAsync(
            string toEmail,
            string toName,
            string subject,
            string body,
            CancellationToken cancellationToken = default)
        {
            if (ShouldThrow)
            {
                throw new InvalidOperationException("Simulated SMTP outage");
            }

            SentMessages.Add((toEmail, toName, subject, body));
            return Task.CompletedTask;
        }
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
