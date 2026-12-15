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

namespace ClinicBooking.Tests;

public class TelehealthTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly FakeTimeProvider _timeProvider;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly RecordingEmailService _email;
    private readonly List<string> _capturedLogs;
    private readonly ClinicServiceCatalog _catalog;
    private readonly AppointmentService _appointments;
    private readonly TelehealthService _telehealth;
    private readonly QueueService _queue;
    private readonly AppointmentReminderService _reminders;
    private readonly PatientService _patients;
    private readonly DoctorService _doctors;
    private readonly DoctorAccountService _doctorAccounts;

    // Monday 2026-12-14 08:00 Asia/Manila (00:00 UTC)
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly DateOnly Tomorrow = new(2026, 12, 15);

    public TelehealthTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _email = new RecordingEmailService();
        _capturedLogs = [];

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(new CapturingLoggerFactory(_capturedLogs));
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
        services.AddSingleton<IEmailService>(_email);
        services.AddScoped<NotificationService>();
        services.AddScoped<ClinicServiceCatalog>();
        services.AddScoped<ServiceBookingRuleService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<QueueService>();
        services.AddScoped<PatientService>();
        services.AddScoped<DoctorService>();
        services.AddScoped<StaffService>();
        services.AddScoped<DoctorAccountService>();
        services.AddScoped<TelehealthService>();
        services.AddScoped<AppointmentService>();
        services.AddScoped<AppointmentReminderService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();
        IdentitySeeder.SeedAsync(_provider).GetAwaiter().GetResult();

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
            DateOfBirth = new DateOnly(2019, 4, 10),
            GuardianUserId = "user-p1",
            Relationship = "Child",
            CreatedAt = FixedUtcNow.UtcDateTime
        });
        _db.SaveChanges();

        _clock = _provider.GetRequiredService<ClinicClock>();
        _catalog = _provider.GetRequiredService<ClinicServiceCatalog>();
        _appointments = _provider.GetRequiredService<AppointmentService>();
        _telehealth = _provider.GetRequiredService<TelehealthService>();
        _queue = _provider.GetRequiredService<QueueService>();
        _reminders = _provider.GetRequiredService<AppointmentReminderService>();
        _patients = _provider.GetRequiredService<PatientService>();
        _doctors = _provider.GetRequiredService<DoctorService>();
        _doctorAccounts = _provider.GetRequiredService<DoctorAccountService>();
    }

    [Fact]
    public async Task LinkValidation_EnforcesHttpsAndMax500Chars_AndNeverWritesLinkToLogs()
    {
        Assert.False(TelehealthService.ValidateMeetingLink("http://meet.example.com/room").IsValid);
        Assert.False(TelehealthService.ValidateMeetingLink("javascript:alert(1)").IsValid);
        Assert.False(TelehealthService.ValidateMeetingLink("ftp://files.example.com/room").IsValid);
        Assert.False(TelehealthService.ValidateMeetingLink("/relative/room").IsValid);
        Assert.False(TelehealthService.ValidateMeetingLink("https://meet.example.com/has space").IsValid);

        var over500 = "https://meet.example.com/" + new string('a', 480);
        Assert.True(over500.Length > 500);
        Assert.False(TelehealthService.ValidateMeetingLink(over500).IsValid);

        var exact500 = "https://meet.example.com/" + new string('a', 500 - "https://meet.example.com/".Length);
        Assert.Equal(500, exact500.Length);
        Assert.True(TelehealthService.ValidateMeetingLink(exact500).IsValid);

        var onlineSvc = await CreateOnlineServiceAsync();
        var booked = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = onlineSvc.Id,
            StartTime = Tomorrow.ToDateTime(new TimeOnly(10, 0)),
            EndTime = Tomorrow.ToDateTime(new TimeOnly(10, 30)),
            Reason = "Online follow-up"
        }, isPatientActor: false);
        Assert.True(booked.Success);

        var secretLink = "https://meet.example.com/secret-room-token-998877";
        _capturedLogs.Clear();
        var setRes = await _telehealth.SetMeetingLinkAsync(
            booked.AppointmentId!.Value,
            secretLink,
            isStaffOrAdmin: true,
            userId: "staff-1",
            actor: "staff@clinic.example (Staff)");
        Assert.True(setRes.Success);

        // Meeting link must NEVER be written to logs or audit notes.
        Assert.DoesNotContain(_capturedLogs, log => log.Contains(secretLink, StringComparison.OrdinalIgnoreCase));
        var history = await _db.AppointmentStatusHistories
            .AsNoTracking()
            .Where(h => h.AppointmentId == booked.AppointmentId.Value)
            .ToListAsync();
        Assert.DoesNotContain(history, h => (h.Notes ?? string.Empty).Contains(secretLink, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LinkVisibilityAndPermissions_RestrictToOwnerGuardianAssignedDoctorAndStaff()
    {
        var dependent = await _db.Patients.SingleAsync(p => p.GuardianUserId == "user-p1");
        var doc1User = (await _doctorAccounts.CreateAsync(1, "clara.reyes@clinic.example", "Doctor#Pass1")).User!;
        var doc2User = (await _doctorAccounts.CreateAsync(2, "marcus.chen@clinic.example", "Doctor#Pass1")).User!;
        var onlineSvc = await CreateOnlineServiceAsync();

        var booked = await _appointments.CreateAsync(new Appointment
        {
            PatientId = dependent.Id,
            DoctorId = 1,
            ClinicServiceId = onlineSvc.Id,
            StartTime = Tomorrow.ToDateTime(new TimeOnly(11, 0)),
            EndTime = Tomorrow.ToDateTime(new TimeOnly(11, 30)),
            Reason = "Pediatric telehealth"
        }, isPatientActor: false);
        Assert.True(booked.Success);
        var apptId = booked.AppointmentId!.Value;

        // Assigned doctor CAN set link; other doctor and patient are Forbidden!
        var otherDocSet = await _telehealth.SetMeetingLinkAsync(apptId, "https://meet.example.com/x", false, doc2User.Id, "doc2");
        Assert.True(otherDocSet.Forbidden);

        var patientSet = await _telehealth.SetMeetingLinkAsync(apptId, "https://meet.example.com/x", false, "user-p1", "patient");
        Assert.True(patientSet.Forbidden);

        var doc1Set = await _telehealth.SetMeetingLinkAsync(apptId, "https://meet.example.com/peds-1", false, doc1User.Id, "doc1");
        Assert.True(doc1Set.Success);

        var appt = await _appointments.GetByIdAsync(apptId);
        Assert.NotNull(appt);

        // Visibility rules: guardian (user-p1), assigned doctor (1), and Staff/Admin CAN view; other patient (user-p2) and other doctor (2) CANNOT.
        Assert.True(TelehealthService.CanViewMeetingLink(appt, isStaffOrAdmin: true, userId: "staff-1", ownDoctorId: null));
        Assert.True(TelehealthService.CanViewMeetingLink(appt, isStaffOrAdmin: false, userId: "user-p1", ownDoctorId: null));
        Assert.True(TelehealthService.CanViewMeetingLink(appt, isStaffOrAdmin: false, userId: doc1User.Id, ownDoctorId: 1));
        Assert.False(TelehealthService.CanViewMeetingLink(appt, isStaffOrAdmin: false, userId: "user-p2", ownDoctorId: null));
        Assert.False(TelehealthService.CanViewMeetingLink(appt, isStaffOrAdmin: false, userId: doc2User.Id, ownDoctorId: 2));

        // Page handler enforces Forbid for patient posting SaveMeetingLink.
        var patientDetails = AttachContext(
            new Pages.Appointments.DetailsModel(
                _appointments, _patients, _clock, _doctors, telehealthService: _telehealth),
            MakePrincipal("user-p1", "liam.carter@example.com", Roles.Patient));
        patientDetails.MeetingLinkInput = "https://meet.example.com/hijack";
        Assert.IsType<ForbidResult>(await patientDetails.OnPostSaveMeetingLinkAsync(apptId));
    }

    [Fact]
    public async Task JoinWindow_ShowsJoinOnlyWhenConfirmedAndBetween15MinBeforeStartAndEndTime()
    {
        var onlineSvc = await CreateOnlineServiceAsync();
        var start = Today.ToDateTime(new TimeOnly(10, 0));
        var end = Today.ToDateTime(new TimeOnly(10, 30));

        var appt = new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = onlineSvc.Id,
            StartTime = start,
            EndTime = end,
            Reason = "Telehealth consult",
            Status = AppointmentStatus.Confirmed,
            IsOnline = true,
            MeetingLink = "https://meet.example.com/room-100"
        };

        // 16 min before start -> false
        Assert.False(_telehealth.CanPatientJoinNow(appt, start.AddMinutes(-16)));
        // 15 min before start -> true
        Assert.True(_telehealth.CanPatientJoinNow(appt, start.AddMinutes(-15)));
        // During visit -> true
        Assert.True(_telehealth.CanPatientJoinNow(appt, start.AddMinutes(10)));
        // Exactly at end time -> true
        Assert.True(_telehealth.CanPatientJoinNow(appt, end));
        // 1 min after end time -> false
        Assert.False(_telehealth.CanPatientJoinNow(appt, end.AddMinutes(1)));

        // Non-Confirmed status -> false even inside window.
        appt.Status = AppointmentStatus.Pending;
        Assert.False(_telehealth.CanPatientJoinNow(appt, start));

        appt.Status = AppointmentStatus.InConsultation;
        Assert.False(_telehealth.CanPatientJoinNow(appt, start));

        // Missing link -> false even when Confirmed inside window.
        appt.Status = AppointmentStatus.Confirmed;
        appt.MeetingLink = null;
        Assert.False(_telehealth.CanPatientJoinNow(appt, start));

        await Task.CompletedTask;
    }

    [Fact]
    public async Task OnlineTransitions_SkipQueueBoard_AllowDirectConfirmedToInConsultationToCompleted_AndKeepNoShowGrace()
    {
        var onlineSvc = await CreateOnlineServiceAsync();

        var visit1 = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = onlineSvc.Id,
            StartTime = Today.ToDateTime(new TimeOnly(10, 0)),
            EndTime = Today.ToDateTime(new TimeOnly(10, 30)),
            Reason = "Online visit 1"
        }, isPatientActor: false);
        Assert.True(visit1.Success);

        var visit2 = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 2,
            DoctorId = 1,
            ClinicServiceId = onlineSvc.Id,
            StartTime = Today.ToDateTime(new TimeOnly(11, 0)),
            EndTime = Today.ToDateTime(new TimeOnly(11, 30)),
            Reason = "Online visit 2 (no-show)"
        }, isPatientActor: false);
        Assert.True(visit2.Success);

        // 1. Online visits are excluded from physical QueueBoard and CheckInAsync is rejected.
        var board = await _queue.GetQueueBoardAsync();
        Assert.DoesNotContain(board.ReadyToCheckInToday, a => a.Id == visit1.AppointmentId || a.Id == visit2.AppointmentId);

        var checkIn = await _appointments.CheckInAsync(visit1.AppointmentId!.Value, "staff@clinic.example (Staff)");
        Assert.False(checkIn.Success);
        Assert.Contains("physical waiting queue", checkIn.Error, StringComparison.OrdinalIgnoreCase);

        // 2. Direct Confirmed -> InConsultation -> Completed succeeds with proper status history!
        var startRes = await _appointments.StartConsultationAsync(visit1.AppointmentId.Value, "clara.reyes@clinic.example (Doctor)");
        Assert.True(startRes.Success);

        var completeRes = await _appointments.CompleteAsync(visit1.AppointmentId.Value, "clara.reyes@clinic.example (Doctor)");
        Assert.True(completeRes.Success);

        var saved1 = await _appointments.GetByIdAsync(visit1.AppointmentId.Value);
        Assert.Equal(AppointmentStatus.Completed, saved1!.Status);
        Assert.Contains(saved1.StatusHistory, h =>
            h.FromStatus == AppointmentStatus.Confirmed &&
            h.ToStatus == AppointmentStatus.InConsultation);
        Assert.Contains(saved1.StatusHistory, h =>
            h.FromStatus == AppointmentStatus.InConsultation &&
            h.ToStatus == AppointmentStatus.Completed);

        // 3. NoShow grace rule (15 min) applies to online visits too.
        // Clock is 08:00, visit2 starts at 11:00 -> advance to 11:10 (before grace) -> rejected.
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 3, 10, 0, TimeSpan.Zero)); // 11:10 Manila
        Assert.False((await _appointments.MarkNoShowAsync(visit2.AppointmentId!.Value, "clara.reyes@clinic.example (Doctor)")).Success);

        // Advance to 11:15 Manila (at grace deadline) -> succeeds!
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 3, 15, 0, TimeSpan.Zero)); // 11:15 Manila
        var noShow = await _appointments.MarkNoShowAsync(visit2.AppointmentId.Value, "clara.reyes@clinic.example (Doctor)");
        Assert.True(noShow.Success);
    }

    [Fact]
    public async Task Reminders_IncludeLinkOnlyWhenSet_AndNotifyDoctor24HoursBeforeWhenLinkMissing()
    {
        var onlineSvc = await CreateOnlineServiceAsync();

        // Online visit 1: link missing, starts in 12 hours (within 24h reminder window).
        var missingLinkVisit = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = onlineSvc.Id,
            StartTime = Tomorrow.ToDateTime(new TimeOnly(8, 0)), // 24h from 2026-12-14 08:00
            EndTime = Tomorrow.ToDateTime(new TimeOnly(8, 30)),
            Reason = "Online without link"
        }, isPatientActor: false);
        Assert.True(missingLinkVisit.Success);

        // Confirmation email says "The doctor will add the link soon" when link is missing.
        Assert.Contains(_email.SentMessages, m =>
            m.ToEmail == "liam.carter@example.com" &&
            m.Body.Contains(TelehealthService.MissingLinkMessage, StringComparison.Ordinal));

        // Online visit 2: link IS set, starts in 20 hours (within 24h window).
        var withLinkVisit = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 2,
            DoctorId = 2,
            ClinicServiceId = onlineSvc.Id,
            StartTime = Today.ToDateTime(new TimeOnly(15, 0)),
            EndTime = Today.ToDateTime(new TimeOnly(15, 30)),
            Reason = "Online with link"
        }, isPatientActor: false);
        Assert.True(withLinkVisit.Success);

        var linkUrl = "https://meet.example.com/visit-2-ready";
        Assert.True((await _telehealth.SetMeetingLinkAsync(withLinkVisit.AppointmentId!.Value, linkUrl, true, "staff-1", "staff")).Success);

        _email.SentMessages.Clear();
        _capturedLogs.Clear();

        var run = await _reminders.ProcessDueRemindersAsync();
        Assert.Equal(2, run.SentCount);

        // Patient 1 reminder (missing link) mentions doctor will add link soon; Doctor 1 receives missing-link reminder!
        Assert.Contains(_email.SentMessages, m =>
            m.ToEmail == "liam.carter@example.com" &&
            m.Subject.Contains("Reminder") &&
            m.Body.Contains(TelehealthService.MissingLinkMessage));
        Assert.Contains(_email.SentMessages, m =>
            m.ToEmail == "clara.reyes@clinic.example" &&
            m.Subject.Contains("Add Online Meeting Link"));

        // Patient 2 reminder includes meeting link; Doctor 2 does NOT get missing-link reminder because link is set!
        Assert.Contains(_email.SentMessages, m =>
            m.ToEmail == "maya.brooks@example.com" &&
            m.Subject.Contains("Reminder") &&
            m.Body.Contains(linkUrl));
        Assert.DoesNotContain(_email.SentMessages, m =>
            m.ToEmail == "marcus.chen@clinic.example" &&
            m.Subject.Contains("Add Online Meeting Link"));

        // Meeting link was never written to logs during reminder pass.
        Assert.DoesNotContain(_capturedLogs, log => log.Contains(linkUrl, StringComparison.OrdinalIgnoreCase));

        // Second pass does not duplicate doctor missing-link reminder.
        _email.SentMessages.Clear();
        await _reminders.ProcessDueRemindersAsync();
        Assert.Empty(_email.SentMessages);
    }

    private async Task<ClinicService> CreateOnlineServiceAsync()
    {
        var res = await _catalog.CreateAsync(new ClinicService
        {
            Name = $"Telehealth Consult {Guid.NewGuid():N}"[..32],
            DurationMinutes = 30,
            IsActive = true,
            Mode = ServiceMode.Online
        });
        Assert.True(res.Success);
        return res.Service!;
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
        public List<(string ToEmail, string ToName, string Subject, string Body)> SentMessages { get; } = [];

        public Task SendAsync(
            string toEmail,
            string toName,
            string subject,
            string body,
            CancellationToken cancellationToken = default)
        {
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

    private sealed class CapturingLoggerFactory(List<string> logs) : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider) { }
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(logs);
        public void Dispose() { }
    }

    private sealed class CapturingLogger(List<string> logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            logs.Add(formatter(state, exception));
    }
}
