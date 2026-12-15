using System.Security.Claims;
using System.Text;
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
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Tests;

public class PatientConveniencesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _timeProvider;
    private readonly ClinicClock _clock;
    private readonly ScheduleService _scheduleService;
    private readonly AvailabilityService _availabilityService;
    private readonly PatientService _patientService;
    private readonly DoctorService _doctorService;
    private readonly ClinicServiceCatalog _serviceCatalog;
    private readonly IcsCalendarService _icsService;
    private readonly RecordingEmailService _email = new();
    private readonly WaitlistService _waitlistService;
    private readonly AppointmentService _appointmentService;
    private readonly AppointmentReminderService _reminderService;

    // 2026-12-07 08:00 Asia/Manila (00:00 UTC), Monday.
    private static readonly DateTimeOffset DefaultUtcNow = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly TargetMonday = new(2026, 12, 14);

    public PatientConveniencesTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _db.Users.AddRange(
            new IdentityUser { Id = "user-p1", UserName = "liam.carter@example.com", Email = "liam.carter@example.com" },
            new IdentityUser { Id = "user-p2", UserName = "maya.brooks@example.com", Email = "maya.brooks@example.com" });
        _db.SaveChanges();

        var p1 = _db.Patients.Single(p => p.Id == 1);
        var p2 = _db.Patients.Single(p => p.Id == 2);
        p1.UserId = "user-p1";
        p2.UserId = "user-p2";
        _db.SaveChanges();

        _timeProvider = new FakeTimeProvider(DefaultUtcNow);
        _clock = ClinicClock.Create(_timeProvider);
        _scheduleService = new ScheduleService(_db, _clock);
        _availabilityService = new AvailabilityService(_db, _clock, _scheduleService);
        _patientService = new PatientService(_db, _clock);
        _doctorService = new DoctorService(_db);
        _serviceCatalog = new ClinicServiceCatalog(_db);
        _icsService = new IcsCalendarService(_clock);
        _waitlistService = new WaitlistService(
            _db,
            _availabilityService,
            _scheduleService,
            _email,
            _clock,
            NullLogger<WaitlistService>.Instance);
        _appointmentService = new AppointmentService(
            _db,
            _availabilityService,
            _email,
            _clock,
            NullLogger<AppointmentService>.Instance,
            waitlistService: _waitlistService);
        _reminderService = new AppointmentReminderService(
            _db,
            _email,
            _clock,
            NullLogger<AppointmentReminderService>.Instance);
    }

    [Fact]
    public async Task IcsCalendarService_AndDownloadHandler_ProduceValidManilaIcs_OnlyForConfirmedAndAuthorized()
    {
        var confirmed = SeedAppointment(1, 1, 1, TargetMonday, 9, 30, 10, 0, AppointmentStatus.Confirmed, "Checkup");
        var pending = SeedAppointment(1, 1, 1, TargetMonday, 10, 30, 11, 0, AppointmentStatus.Pending, "Pending checkup");
        await _db.SaveChangesAsync();

        var loadedConfirmed = (await _appointmentService.GetByIdAsync(confirmed.Id))!;
        var ics = _icsService.BuildAppointmentIcs(loadedConfirmed);

        Assert.Contains("BEGIN:VCALENDAR", ics);
        Assert.Contains("BEGIN:VTIMEZONE", ics);
        Assert.Contains("TZID:Asia/Manila", ics);
        Assert.Contains("TZOFFSETFROM:+0800", ics);
        Assert.Contains("TZOFFSETTO:+0800", ics);
        Assert.Contains("DTSTART;TZID=Asia/Manila:20261214T093000", ics);
        Assert.Contains("DTEND;TZID=Asia/Manila:20261214T100000", ics);
        Assert.Contains($"UID:{loadedConfirmed.BookingReference}-{loadedConfirmed.Id}@clinicbooking.local", ics);
        Assert.Contains("LOCATION:ClinicBooking", ics);
        Assert.Contains(loadedConfirmed.BookingReference, ics);

        // Second appointment produces a distinct UID.
        var loadedPending = (await _appointmentService.GetByIdAsync(pending.Id))!;
        var ics2 = _icsService.BuildAppointmentIcs(loadedPending);
        Assert.NotEqual(
            ExtractLine(ics, "UID:"),
            ExtractLine(ics2, "UID:"));

        var p1Principal = MakePatientPrincipal("user-p1", "liam.carter@example.com");
        var p2Principal = MakePatientPrincipal("user-p2", "maya.brooks@example.com");

        var p1Details = AttachContext(
            new Pages.Appointments.DetailsModel(_appointmentService, _patientService, _clock, _doctorService, _icsService),
            p1Principal);
        var download = await p1Details.OnGetDownloadIcsAsync(confirmed.Id);
        var fileResult = Assert.IsType<FileContentResult>(download);
        Assert.Equal("text/calendar; charset=utf-8", fileResult.ContentType);
        Assert.EndsWith(".ics", fileResult.FileDownloadName);
        Assert.Contains("TZID:Asia/Manila", Encoding.UTF8.GetString(fileResult.FileContents));

        // Pending appointment cannot be downloaded as .ics.
        Assert.IsType<BadRequestObjectResult>(await p1Details.OnGetDownloadIcsAsync(pending.Id));

        // Another patient cannot download Liam's .ics.
        var p2Details = AttachContext(
            new Pages.Appointments.DetailsModel(_appointmentService, _patientService, _clock, _doctorService, _icsService),
            p2Principal);
        Assert.IsType<ForbidResult>(await p2Details.OnGetDownloadIcsAsync(confirmed.Id));
    }

    [Fact]
    public async Task DependentIsolation_AllowsOwnAccountToBookAndManage_AndBlocksOtherAccounts()
    {
        var added = await _patientService.AddDependentAsync(
            guardianUserId: "user-p1",
            firstName: "Leo",
            lastName: "Carter",
            dateOfBirth: new DateOnly(2018, 5, 10),
            relationship: "Child");
        Assert.True(added.Success);
        var leo = added.Dependent!;
        Assert.Null(leo.UserId);
        Assert.Equal("user-p1", leo.GuardianUserId);
        Assert.True(leo.IsDependent);

        var p1Principal = MakePatientPrincipal("user-p1", "liam.carter@example.com");
        var p2Principal = MakePatientPrincipal("user-p2", "maya.brooks@example.com");

        // Account 1 books an appointment for dependent Leo via "Who is this for?".
        var p1Create = AttachContext(
            new Pages.Appointments.CreateModel(
                _appointmentService, _availabilityService, _patientService, _doctorService, _serviceCatalog, _clock, _waitlistService),
            p1Principal);
        p1Create.PatientBooking = new Pages.Appointments.CreateModel.PatientSlotBookingInput
        {
            PatientId = leo.Id,
            ServiceId = 1,
            DoctorId = 2,
            Date = TargetMonday,
            SlotStart = TargetMonday.ToDateTime(new TimeOnly(9, 0)).ToString("yyyy-MM-ddTHH:mm"),
            Reason = "Pediatric checkup"
        };
        Assert.IsType<RedirectToPageResult>(await p1Create.OnPostAsync());

        var leoAppt = await _db.Appointments.AsNoTracking().SingleAsync(a => a.PatientId == leo.Id);

        // Account 1 sees Leo's appointment on /Appointments and can view Leo's profile and appointment details.
        var p1Index = AttachContext(new Pages.Appointments.IndexModel(_appointmentService, _doctorService, _patientService), p1Principal);
        Assert.IsType<PageResult>(await p1Index.OnGetAsync());
        Assert.Contains(p1Index.Appointments, a => a.Id == leoAppt.Id);

        var p1PatientDetails = AttachContext(new Pages.Patients.DetailsModel(_patientService), p1Principal);
        Assert.IsType<PageResult>(await p1PatientDetails.OnGetAsync(leo.Id));

        // Account 2 cannot view/edit/remove Leo, cannot book for Leo, and cannot view/cancel/reschedule Leo's appointment.
        var p2PatientDetails = AttachContext(new Pages.Patients.DetailsModel(_patientService), p2Principal);
        Assert.IsType<ForbidResult>(await p2PatientDetails.OnGetAsync(leo.Id));

        var p2PatientEdit = AttachContext(new Pages.Patients.EditModel(_patientService, _clock), p2Principal);
        Assert.IsType<ForbidResult>(await p2PatientEdit.OnGetAsync(leo.Id));
        Assert.IsType<ForbidResult>(await p2PatientEdit.OnPostAsync(leo.Id));

        var p2Family = AttachContext(new Pages.Account.FamilyModel(_patientService, _clock), p2Principal);
        Assert.IsType<ForbidResult>(await p2Family.OnPostRemoveAsync(leo.Id));

        var p2Create = AttachContext(
            new Pages.Appointments.CreateModel(
                _appointmentService, _availabilityService, _patientService, _doctorService, _serviceCatalog, _clock, _waitlistService),
            p2Principal);
        p2Create.PatientBooking = new Pages.Appointments.CreateModel.PatientSlotBookingInput
        {
            PatientId = leo.Id,
            ServiceId = 1,
            DoctorId = 2,
            Date = TargetMonday,
            SlotStart = TargetMonday.ToDateTime(new TimeOnly(10, 0)).ToString("yyyy-MM-ddTHH:mm"),
            Reason = "Tampered dependent booking"
        };
        Assert.IsType<ForbidResult>(await p2Create.OnPostAsync());

        var p2Details = AttachContext(
            new Pages.Appointments.DetailsModel(_appointmentService, _patientService, _clock, _doctorService, _icsService),
            p2Principal);
        Assert.IsType<ForbidResult>(await p2Details.OnGetAsync(leoAppt.Id));
        Assert.IsType<ForbidResult>(await p2Details.OnPostCancelAsync(leoAppt.Id));

        var p2Reschedule = AttachContext(
            new Pages.Appointments.RescheduleModel(_appointmentService, _availabilityService, _patientService, _clock),
            p2Principal);
        Assert.IsType<ForbidResult>(await p2Reschedule.OnGetAsync(leoAppt.Id));
    }

    [Fact]
    public async Task DependentReminders_GoToGuardianAccountEmail()
    {
        var added = await _patientService.AddDependentAsync(
            "user-p1", "Leo", "Carter", new DateOnly(2018, 5, 10), "Child");
        Assert.True(added.Success);

        // Even if the dependent patient row holds a different email, reminders must go to the guardian account's email.
        var leoEntity = await _db.Patients.SingleAsync(p => p.Id == added.Dependent!.Id);
        leoEntity.Email = "other-unused@example.com";
        await _db.SaveChangesAsync();

        // Schedule Leo's confirmed appointment 12 hours from fake clock (2026-12-13 21:00 Manila -> appt 2026-12-14 09:00 Manila).
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 13, 13, 0, 0, TimeSpan.Zero));
        SeedAppointment(leoEntity.Id, 2, 1, TargetMonday, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Vaccination");
        await _db.SaveChangesAsync();

        var run = await _reminderService.ProcessDueRemindersAsync();
        Assert.Equal(1, run.SentCount);
        var sent = Assert.Single(_email.Sent);
        Assert.Equal("liam.carter@example.com", sent.ToEmail);
        Assert.Contains("Leo Carter", sent.Body);
    }

    [Fact]
    public async Task Waitlist_MatchesFreedSlotsOnCancelAndDecline_EnforcesFirstToBook_AndExpiresAcrossMidnight()
    {
        // Configure Doctor 1 on Monday to work only 09:00-10:00 (2 x 30-min slots) so we can easily fill the day.
        var shortSchedule = ScheduleService.ClinicDays.Select(day => new DoctorDayScheduleInput(
            day,
            IsWorkingDay: true,
            StartTime: new TimeOnly(9, 0),
            EndTime: new TimeOnly(10, 0),
            BreakStartTime: null,
            BreakEndTime: null)).ToList();
        Assert.True((await _scheduleService.SaveDoctorScheduleAsync(1, shortSchedule)).Success);

        // While slots are open, joining waitlist is rejected.
        var openJoin = await _waitlistService.JoinAsync(1, 1, 1, TargetMonday, "Want earlier visit");
        Assert.False(openJoin.Success);

        // Fill Doctor 1's entire Monday schedule: 09:00-09:30 Confirmed (Patient 3) and 09:30-10:00 Pending (Patient 4).
        var confirmedSlot = SeedAppointment(3, 1, 1, TargetMonday, 9, 0, 9, 30, AppointmentStatus.Confirmed, "Slot 1");
        var pendingSlot = SeedAppointment(4, 1, 1, TargetMonday, 9, 30, 10, 0, AppointmentStatus.Pending, "Slot 2");
        await _db.SaveChangesAsync();

        // Now zero slots are available: Patient 1 (30m), Patient 2 (15m), Patient 5 (60m) join the waitlist.
        var w1 = await _waitlistService.JoinAsync(1, 1, 1, TargetMonday, "30-min consult"); // 30m
        var w2 = await _waitlistService.JoinAsync(2, 1, 2, TargetMonday, "15-min follow-up"); // 15m
        var w5 = await _waitlistService.JoinAsync(5, 1, 4, TargetMonday, "60-min specialist"); // 60m
        Assert.True(w1.Success);
        Assert.True(w2.Success);
        Assert.True(w5.Success);

        // Duplicate entry rejected.
        Assert.False((await _waitlistService.JoinAsync(1, 1, 1, TargetMonday, "Duplicate")).Success);

        // Cancel confirmedSlot (frees 09:00-09:30 = 30 min): notifies Patient 1 (30m) and Patient 2 (15m), NOT Patient 5 (60m)!
        _email.Sent.Clear();
        var cancelResult = await _appointmentService.CancelAsync(confirmedSlot.Id, isPatientActor: false);
        Assert.True(cancelResult.Success);

        var waitlistEmailsAfterCancel = _email.Sent.Where(e => e.Subject.Contains("Slot Opened")).ToList();
        Assert.Equal(2, waitlistEmailsAfterCancel.Count);
        Assert.Contains(waitlistEmailsAfterCancel, e => e.ToEmail == "liam.carter@example.com");
        Assert.Contains(waitlistEmailsAfterCancel, e => e.ToEmail == "maya.brooks@example.com");
        Assert.DoesNotContain(waitlistEmailsAfterCancel, e => e.ToEmail == "owen.wright@example.com");

        // First to book wins: Patient 1 grabs 09:00-09:30; Patient 2 attempting 09:00-09:15 is blocked by conflict check.
        var firstBook = await _appointmentService.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, TargetMonday.ToDateTime(new TimeOnly(9, 0)), "Claimed freed slot"),
            isPatientActor: true);
        Assert.True(firstBook.Success);

        var secondBook = await _appointmentService.BookSlotAsync(
            new SlotBookingRequest(2, 1, 2, TargetMonday.ToDateTime(new TimeOnly(9, 0)), "Too late"),
            isPatientActor: true);
        Assert.False(secondBook.Success);
        Assert.True(secondBook.IsConflict);

        // Decline pendingSlot (frees 09:30-10:00 = 30 min): notifies Patient 2 (and Patient 1 if non-conflicting).
        _email.Sent.Clear();
        var declineResult = await _appointmentService.DeclineAsync(pendingSlot.Id, "Doctor unavailable for pending request");
        Assert.True(declineResult.Success);
        Assert.Contains(_email.Sent, e => e.Subject.Contains("Slot Opened") && e.ToEmail == "maya.brooks@example.com");

        // Patient 1 cannot leave Patient 2's waitlist entry, but can leave own entry.
        var p1Principal = MakePatientPrincipal("user-p1", "liam.carter@example.com");
        var p1WaitlistPage = AttachContext(new Pages.Waitlist.IndexModel(_waitlistService, _patientService, _clock), p1Principal);
        Assert.IsType<ForbidResult>(await p1WaitlistPage.OnPostLeaveAsync(w2.EntryId!.Value));
        Assert.IsType<RedirectToPageResult>(await p1WaitlistPage.OnPostLeaveAsync(w1.EntryId!.Value));
        Assert.Equal(WaitlistStatus.Left, (await _db.WaitlistEntries.AsNoTracking().SingleAsync(w => w.Id == w1.EntryId.Value)).Status);

        // Advance across Manila midnight past TargetMonday (2026-12-14 16:05 UTC == 2026-12-15 00:05 Asia/Manila).
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 16, 5, 0, TimeSpan.Zero));
        var expiredCount = await _waitlistService.ExpirePastEntriesAsync();
        Assert.Equal(2, expiredCount); // w2 and w5 expired; w1 was already Left.
        Assert.Equal(WaitlistStatus.Expired, (await _db.WaitlistEntries.AsNoTracking().SingleAsync(w => w.Id == w2.EntryId.Value)).Status);
        Assert.Equal(WaitlistStatus.Expired, (await _db.WaitlistEntries.AsNoTracking().SingleAsync(w => w.Id == w5.EntryId!.Value)).Status);
    }

    private Appointment SeedAppointment(
        int patientId,
        int doctorId,
        int serviceId,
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
            ClinicServiceId = serviceId,
            StartTime = date.ToDateTime(new TimeOnly(startH, startM)),
            EndTime = date.ToDateTime(new TimeOnly(endH, endM)),
            Reason = reason,
            Status = status,
            CreatedAt = _clock.UtcNow
        };
        _db.Appointments.Add(appt);
        return appt;
    }

    private static string ExtractLine(string ics, string prefix) =>
        ics.Split("\r\n").Single(line => line.StartsWith(prefix, StringComparison.Ordinal));

    private static ClaimsPrincipal MakePatientPrincipal(string userId, string email) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Name, email),
            new Claim(ClaimTypes.Role, Roles.Patient)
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
        _db.Dispose();
        _connection.Dispose();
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
