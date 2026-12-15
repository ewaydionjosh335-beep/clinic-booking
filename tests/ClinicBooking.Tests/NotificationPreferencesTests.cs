using System.Security.Claims;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Pages.Account;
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

namespace ClinicBooking.Tests;

public class NotificationPreferencesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly FakeTimeProvider _timeProvider;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly RecordingEmailService _email;
    private readonly NotificationPreferenceService _preferences;
    private readonly NotificationService _notifications;
    private readonly AppointmentService _appointments;
    private readonly AppointmentReminderService _reminders;
    private readonly WaitlistService _waitlist;
    private readonly PatientService _patients;

    // Monday 2026-12-14 08:00 Asia/Manila (00:00 UTC)
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly DateOnly Tomorrow = new(2026, 12, 15);

    public NotificationPreferencesTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _email = new RecordingEmailService();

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
        services.AddSingleton<IEmailService>(_email);
        services.AddScoped<NotificationPreferenceService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<ClinicServiceCatalog>();
        services.AddScoped<ServiceBookingRuleService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<QueueService>();
        services.AddScoped<PatientService>();
        services.AddScoped<DoctorService>();
        services.AddScoped<WaitlistService>();
        services.AddScoped<AppointmentService>();
        services.AddScoped<AppointmentReminderService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();
        IdentitySeeder.SeedAsync(_provider).GetAwaiter().GetResult();

        _db.Users.AddRange(
            new IdentityUser { Id = "user-p1", UserName = "liam.carter@example.com", Email = "liam.carter@example.com" },
            new IdentityUser { Id = "user-p2", UserName = "maya.brooks@example.com", Email = "maya.brooks@example.com" },
            new IdentityUser { Id = "user-doc1", UserName = "clara.reyes@clinic.example", Email = "clara.reyes@clinic.example" },
            new IdentityUser { Id = "user-staff1", UserName = "staff@clinic.example", Email = "staff@clinic.example" },
            new IdentityUser { Id = "user-admin1", UserName = "admin@clinic.example", Email = "admin@clinic.example" });
        _db.SaveChanges();

        var p1 = _db.Patients.Single(p => p.Id == 1);
        p1.UserId = "user-p1";
        var p2 = _db.Patients.Single(p => p.Id == 2);
        p2.UserId = "user-p2";
        var d1 = _db.Doctors.Single(d => d.Id == 1);
        d1.UserId = "user-doc1";
        _db.SaveChanges();

        _clock = _provider.GetRequiredService<ClinicClock>();
        _preferences = _provider.GetRequiredService<NotificationPreferenceService>();
        _notifications = _provider.GetRequiredService<NotificationService>();
        _appointments = _provider.GetRequiredService<AppointmentService>();
        _reminders = _provider.GetRequiredService<AppointmentReminderService>();
        _waitlist = _provider.GetRequiredService<WaitlistService>();
        _patients = _provider.GetRequiredService<PatientService>();

        // Schedule Doctor 1 Mon-Fri 08:00-17:00
        foreach (var dow in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
        {
            _db.DoctorSchedules.Add(new DoctorSchedule
            {
                DoctorId = 1,
                DayOfWeek = dow,
                StartTime = new TimeOnly(8, 0),
                EndTime = new TimeOnly(17, 0),
                IsWorkingDay = true
            });
        }
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Defaults_NoSavedRows_EverythingStaysEnabledAndSends()
    {
        var items = await _preferences.GetForUserAsync("user-p1", [Roles.Patient]);
        Assert.NotEmpty(items);
        Assert.All(items, item =>
        {
            Assert.True(item.EmailEnabled);
            Assert.True(item.PushEnabled);
        });

        Assert.True(await _preferences.ShouldSendAsync("user-p1", NotificationEventType.AppointmentReminder, NotificationChannel.Email));
        Assert.True(await _preferences.ShouldSendAsync("user-p1", NotificationEventType.AppointmentReminder, NotificationChannel.Push));

        var send = await _notifications.SendEmailAsync(
            NotificationEventType.AppointmentReminder,
            "user-p1",
            "liam.carter@example.com",
            "Liam Carter",
            "Test Reminder",
            "Body");
        Assert.True(send.Sent);
        Assert.False(send.SkippedByPreference);
        Assert.Single(_email.Sent);
    }

    [Fact]
    public async Task EssentialEvents_AreLockedAndCannotDisableAllChannels()
    {
        var expectedEssential = new[]
        {
            NotificationEventType.AppointmentConfirmed,
            NotificationEventType.AppointmentDeclined,
            NotificationEventType.AppointmentCancelledByClinic,
            NotificationEventType.AppointmentRescheduledByClinic,
            NotificationEventType.GroupSessionCancelled
        };

        foreach (var ev in expectedEssential)
        {
            Assert.True(NotificationPreferenceService.IsEssential(ev));

            // Disabling both Email and Push must be rejected.
            var reject = await _preferences.SaveForUserAsync(
                "user-p1",
                [Roles.Patient],
                [new NotificationPreferenceUpdate(ev, EmailEnabled: false, PushEnabled: false)]);
            Assert.False(reject.Success);
            Assert.Contains("essential", reject.Error, StringComparison.OrdinalIgnoreCase);
        }

        // Turning off Push while keeping Email enabled on an essential event is allowed.
        var ok = await _preferences.SaveForUserAsync(
            "user-p1",
            [Roles.Patient],
            [new NotificationPreferenceUpdate(NotificationEventType.AppointmentConfirmed, EmailEnabled: true, PushEnabled: false)]);
        Assert.True(ok.Success);
        Assert.True(await _preferences.ShouldSendAsync("user-p1", NotificationEventType.AppointmentConfirmed, NotificationChannel.Email));
        Assert.False(await _preferences.ShouldSendAsync("user-p1", NotificationEventType.AppointmentConfirmed, NotificationChannel.Push));

        // Safety guard: even if a DB row somehow has both channels false on an essential event, email still sends.
        _db.UserNotificationPreferences.Add(new UserNotificationPreference
        {
            UserId = "user-p2",
            EventType = NotificationEventType.AppointmentCancelledByClinic,
            EmailEnabled = false,
            PushEnabled = false,
            UpdatedAtUtc = _clock.UtcNow
        });
        await _db.SaveChangesAsync();

        Assert.True(await _preferences.ShouldSendAsync("user-p2", NotificationEventType.AppointmentCancelledByClinic, NotificationChannel.Email));
    }

    [Fact]
    public async Task PerRoleEvents_FilterByRole_AndPageRejectsForeignEvents()
    {
        var patientEvents = (await _preferences.GetForUserAsync("user-p1", [Roles.Patient]))
            .Select(e => e.EventType).ToHashSet();
        var doctorEvents = (await _preferences.GetForUserAsync("user-doc1", [Roles.Doctor]))
            .Select(e => e.EventType).ToHashSet();
        var staffEvents = (await _preferences.GetForUserAsync("user-staff1", [Roles.Staff]))
            .Select(e => e.EventType).ToHashSet();
        var adminEvents = (await _preferences.GetForUserAsync("user-admin1", [Roles.Admin]))
            .Select(e => e.EventType).ToHashSet();

        // Patient sees patient events only (not doctor-only OnlineVisitLinkReminder).
        Assert.Equal(12, patientEvents.Count);
        Assert.Contains(NotificationEventType.AppointmentReminder, patientEvents);
        Assert.Contains(NotificationEventType.WaitlistSlotAvailable, patientEvents);
        Assert.Contains(NotificationEventType.FeedbackRequest, patientEvents);
        Assert.DoesNotContain(NotificationEventType.OnlineVisitLinkReminder, patientEvents);

        // Doctor sees doctor events only.
        Assert.Equal(4, doctorEvents.Count);
        Assert.Contains(NotificationEventType.OnlineVisitLinkReminder, doctorEvents);
        Assert.Contains(NotificationEventType.GroupSessionCancelled, doctorEvents);
        Assert.DoesNotContain(NotificationEventType.WaitlistSlotAvailable, doctorEvents);
        Assert.DoesNotContain(NotificationEventType.FeedbackRequest, doctorEvents);
        Assert.DoesNotContain(NotificationEventType.QueueNextInLine, doctorEvents);

        // Staff & Admin see only their applicable clinic events.
        Assert.Equal(5, staffEvents.Count);
        Assert.Contains(NotificationEventType.AppointmentRequested, staffEvents);
        Assert.Contains(NotificationEventType.OnlineVisitLinkReminder, staffEvents);
        Assert.DoesNotContain(NotificationEventType.FeedbackRequest, staffEvents);

        Assert.Equal(3, adminEvents.Count);
        Assert.Contains(NotificationEventType.GroupSessionCancelled, adminEvents);
        Assert.Contains(NotificationEventType.OnlineVisitLinkReminder, adminEvents);
        Assert.DoesNotContain(NotificationEventType.AppointmentReminder, adminEvents);

        // Patient posting OnlineVisitLinkReminder via PageModel must be rejected.
        var patientPage = AttachContext(new NotificationsModel(_preferences), CreatePrincipal("user-p1", "liam.carter@example.com", Roles.Patient));
        patientPage.Preferences =
        [
            new NotificationsModel.PreferenceRowInput
            {
                EventType = NotificationEventType.OnlineVisitLinkReminder,
                EmailEnabled = false,
                PushEnabled = false
            }
        ];
        var badPost = await patientPage.OnPostAsync();
        Assert.IsType<PageResult>(badPost);
        Assert.False(patientPage.ModelState.IsValid);
        Assert.Empty(_db.UserNotificationPreferences.Where(p => p.UserId == "user-p1"));

        // Doctor posting valid OnlineVisitLinkReminder toggle via PageModel succeeds and persists.
        var doctorPage = AttachContext(new NotificationsModel(_preferences), CreatePrincipal("user-doc1", "clara.reyes@clinic.example", Roles.Doctor));
        doctorPage.Preferences =
        [
            new NotificationsModel.PreferenceRowInput
            {
                EventType = NotificationEventType.OnlineVisitLinkReminder,
                EmailEnabled = false,
                PushEnabled = true
            }
        ];
        var goodPost = await doctorPage.OnPostAsync();
        Assert.IsType<RedirectToPageResult>(goodPost);
        Assert.False(await _preferences.ShouldSendAsync("user-doc1", NotificationEventType.OnlineVisitLinkReminder, NotificationChannel.Email));
        Assert.True(await _preferences.ShouldSendAsync("user-doc1", NotificationEventType.OnlineVisitLinkReminder, NotificationChannel.Push));
    }

    [Fact]
    public async Task DisabledPreferences_SkipEmailDeliveryAcrossV4ToV7Events()
    {
        // Patient 1 disables email for Reminder, QueueNextInLine, Waitlist, FeedbackRequest, and Patient-initiated Cancel.
        var savePatient = await _preferences.SaveForUserAsync(
            "user-p1",
            [Roles.Patient],
            [
                new(NotificationEventType.AppointmentReminder, EmailEnabled: false, PushEnabled: true),
                new(NotificationEventType.QueueNextInLine, EmailEnabled: false, PushEnabled: true),
                new(NotificationEventType.WaitlistSlotAvailable, EmailEnabled: false, PushEnabled: true),
                new(NotificationEventType.FeedbackRequest, EmailEnabled: false, PushEnabled: true),
                new(NotificationEventType.AppointmentCancelledByPatient, EmailEnabled: false, PushEnabled: true)
            ]);
        Assert.True(savePatient.Success);

        // Doctor 1 disables email for OnlineVisitLinkReminder.
        var saveDoctor = await _preferences.SaveForUserAsync(
            "user-doc1",
            [Roles.Doctor],
            [new(NotificationEventType.OnlineVisitLinkReminder, EmailEnabled: false, PushEnabled: true)]);
        Assert.True(saveDoctor.Success);

        // 1. AppointmentReminder skipped and stamped so it does not loop.
        var reminderAppt = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = new DateTime(2026, 12, 15, 8, 0, 0),
            EndTime = new DateTime(2026, 12, 15, 8, 30, 0),
            Reason = "Online consult missing link",
            Status = AppointmentStatus.Confirmed,
            IsOnline = true,
            CreatedAt = _clock.UtcNow
        };
        _db.Appointments.Add(reminderAppt);
        await _db.SaveChangesAsync();

        _email.Sent.Clear();
        var remRun = await _reminders.ProcessDueRemindersAsync();
        Assert.Equal(1, remRun.DueCount);
        Assert.Equal(0, remRun.SentCount);
        Assert.Equal(0, remRun.FailedCount);
        Assert.Empty(_email.Sent);

        var reloadedRem = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == reminderAppt.Id);
        Assert.NotNull(reloadedRem.ReminderSentAtUtc);
        Assert.NotNull(reloadedRem.MissingLinkReminderSentAtUtc);

        // 2. QueueNextInLine skipped without warning and stamped.
        var q1 = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 2,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = new DateTime(2026, 12, 14, 9, 0, 0),
            EndTime = new DateTime(2026, 12, 14, 9, 30, 0),
            Reason = "Queue first",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = _clock.UtcNow
        };
        var q2 = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = new DateTime(2026, 12, 14, 9, 30, 0),
            EndTime = new DateTime(2026, 12, 14, 10, 0, 0),
            Reason = "Queue second",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = _clock.UtcNow
        };
        _db.Appointments.AddRange(q1, q2);
        await _db.SaveChangesAsync();

        Assert.True((await _appointments.CheckInAsync(q1.Id)).Success);
        Assert.True((await _appointments.CheckInAsync(q2.Id)).Success);
        _email.Sent.Clear();

        var startRes = await _appointments.StartConsultationAsync(q1.Id);
        Assert.True(startRes.Success);
        Assert.Null(startRes.Warning);
        Assert.Empty(_email.Sent);
        var reloadedQ2 = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == q2.Id);
        Assert.NotNull(reloadedQ2.NextInLineNotifiedAtUtc);

        // 3. FeedbackRequest skipped on CompleteAsync.
        Assert.True((await _appointments.StartConsultationAsync(q2.Id)).Success);
        _email.Sent.Clear();
        var completeRes = await _appointments.CompleteAsync(q2.Id);
        Assert.True(completeRes.Success);
        Assert.Empty(_email.Sent);

        // 4. WaitlistSlotAvailable skipped.
        var waitlistDate = new DateOnly(2026, 12, 16);
        _db.WaitlistEntries.Add(new WaitlistEntry
        {
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = 1,
            PreferredDate = waitlistDate,
            Reason = "Notify if open",
            Status = WaitlistStatus.Active,
            CreatedAtUtc = _clock.UtcNow
        });
        await _db.SaveChangesAsync();

        _email.Sent.Clear();
        var wlRun = await _waitlist.NotifyMatchingEntriesForFreedSlotAsync(1, waitlistDate);
        Assert.Equal(1, wlRun.MatchedCount);
        Assert.Equal(0, wlRun.NotifiedCount);
        Assert.Equal(0, wlRun.FailedCount);
        Assert.Empty(_email.Sent);

        // 5. Patient-initiated cancel skipped, while clinic-initiated cancel (essential) still sends.
        var apptPatientCancel = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = new DateTime(2026, 12, 17, 10, 0, 0),
            EndTime = new DateTime(2026, 12, 17, 10, 30, 0),
            Reason = "Patient will cancel",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = _clock.UtcNow
        };
        var apptClinicCancel = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = new DateTime(2026, 12, 17, 11, 0, 0),
            EndTime = new DateTime(2026, 12, 17, 11, 30, 0),
            Reason = "Clinic will cancel",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = _clock.UtcNow
        };
        _db.Appointments.AddRange(apptPatientCancel, apptClinicCancel);
        await _db.SaveChangesAsync();

        _email.Sent.Clear();
        Assert.True((await _appointments.CancelAsync(apptPatientCancel.Id, isPatientActor: true)).Success);
        Assert.Empty(_email.Sent);

        Assert.True((await _appointments.CancelAsync(apptClinicCancel.Id, isPatientActor: false, reason: "Doctor emergency")).Success);
        var clinicCancelEmail = Assert.Single(_email.Sent);
        Assert.Contains("Cancelled", clinicCancelEmail.Subject);
    }

    [Fact]
    public async Task DependentNotifications_FollowGuardianAccountPreferences()
    {
        var depResult = await _patients.AddDependentAsync(
            guardianUserId: "user-p1",
            firstName: "Emma",
            lastName: "Carter",
            dateOfBirth: new DateOnly(2018, 4, 10),
            relationship: "Child",
            phone: "555-0199");
        Assert.True(depResult.Success);
        var dependent = depResult.Dependent!;

        // Guardian disables AppointmentReminder and FeedbackRequest.
        var saved = await _preferences.SaveForUserAsync(
            "user-p1",
            [Roles.Patient],
            [
                new(NotificationEventType.AppointmentReminder, EmailEnabled: false, PushEnabled: true),
                new(NotificationEventType.FeedbackRequest, EmailEnabled: false, PushEnabled: true)
            ]);
        Assert.True(saved.Success);

        // Dependent booking confirmed (essential, still enabled on guardian) -> sends to guardian email.
        _email.Sent.Clear();
        var created = await _appointments.CreateAsync(new Appointment
        {
            PatientId = dependent.Id,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = new DateTime(2026, 12, 15, 8, 0, 0),
            EndTime = new DateTime(2026, 12, 15, 8, 30, 0),
            Reason = "Pediatric checkup"
        }, isPatientActor: false);
        Assert.True(created.Success);
        var confirmEmail = Assert.Single(_email.Sent);
        Assert.Equal("liam.carter@example.com", confirmEmail.ToEmail);
        Assert.Contains("Confirmed", confirmEmail.Subject);

        // Dependent's 24h reminder must be skipped because guardian disabled AppointmentReminder.
        _email.Sent.Clear();
        var remRun = await _reminders.ProcessDueRemindersAsync();
        Assert.Equal(1, remRun.DueCount);
        Assert.Equal(0, remRun.SentCount);
        Assert.Empty(_email.Sent);

        // Dependent's post-visit feedback request must be skipped because guardian disabled FeedbackRequest.
        var depAppt = await _db.Appointments.SingleAsync(a => a.Id == created.AppointmentId!.Value);
        depAppt.Status = AppointmentStatus.InConsultation;
        await _db.SaveChangesAsync();

        _email.Sent.Clear();
        var completed = await _appointments.CompleteAsync(depAppt.Id);
        Assert.True(completed.Success);
        Assert.Empty(_email.Sent);
    }

    private static ClaimsPrincipal CreatePrincipal(string userId, string email, string role) =>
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

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private Dictionary<string, object?> _data = [];
        public IDictionary<string, object?> LoadTempData(HttpContext context) => _data;
        public void SaveTempData(HttpContext context, IDictionary<string, object?> values) => _data = new(values);
    }

    private sealed class RecordingEmailService : IEmailService
    {
        public List<(string ToEmail, string ToName, string Subject, string Body)> Sent { get; } = [];

        public Task SendAsync(
            string toEmail,
            string toName,
            string subject,
            string body,
            CancellationToken cancellationToken = default)
        {
            Sent.Add((toEmail, toName, subject, body));
            return Task.CompletedTask;
        }
    }
}
