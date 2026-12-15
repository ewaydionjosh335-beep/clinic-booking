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
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Tests;

public class QueueTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _timeProvider;
    private readonly ClinicClock _clock;
    private readonly AvailabilityService _availability;
    private readonly ConfigurableEmailService _email = new();
    private readonly AppointmentService _appointments;
    private readonly QueueService _queueService;
    private readonly DoctorService _doctorService;
    private readonly PatientService _patientService;

    // 2026-12-14 08:30 Asia/Manila (00:30 UTC), Monday.
    private static readonly DateTimeOffset DefaultUtcNow = new(2026, 12, 14, 0, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly ClinicToday = new(2026, 12, 14);

    public QueueTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _timeProvider = new FakeTimeProvider(DefaultUtcNow);
        _clock = ClinicClock.Create(_timeProvider);
        _availability = new AvailabilityService(_db, _clock);
        _appointments = new AppointmentService(
            _db,
            _availability,
            _email,
            _clock,
            NullLogger<AppointmentService>.Instance);
        _queueService = new QueueService(_db, _clock);
        _doctorService = new DoctorService(_db);
        _patientService = new PatientService(_db, _clock);
    }

    [Fact]
    public void AppointmentStatus_PreservesExistingEnumIntegers_AndAddsArrivedAndInConsultation()
    {
        Assert.Equal(0, (int)AppointmentStatus.Confirmed);
        Assert.Equal(1, (int)AppointmentStatus.Completed);
        Assert.Equal(2, (int)AppointmentStatus.Cancelled);
        Assert.Equal(3, (int)AppointmentStatus.Pending);
        Assert.Equal(4, (int)AppointmentStatus.NoShow);
        Assert.Equal(5, (int)AppointmentStatus.Arrived);
        Assert.Equal(6, (int)AppointmentStatus.InConsultation);
    }

    [Fact]
    public async Task AllowedTransitions_Succeed_RecordArrivalConsultationTimestampsAndFullHistory()
    {
        var appt = SeedAppointment(1, 1, ClinicToday, 9, 0, 9, 30, AppointmentStatus.Confirmed);
        await _db.SaveChangesAsync();

        // Confirmed -> Arrived at 08:50 Manila (00:50 UTC)
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 0, 50, 0, TimeSpan.Zero));
        var checkIn = await _appointments.CheckInAsync(appt.Id, actor: "staff@clinic.example (Staff)");
        Assert.True(checkIn.Success);

        // Arrived -> InConsultation at 09:05 Manila (01:05 UTC)
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 1, 5, 0, TimeSpan.Zero));
        var start = await _appointments.StartConsultationAsync(appt.Id, actor: "clara.reyes@clinic.example (Doctor)");
        Assert.True(start.Success);

        // InConsultation -> Completed at 09:30 Manila (01:30 UTC)
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 1, 30, 0, TimeSpan.Zero));
        var complete = await _appointments.CompleteAsync(appt.Id, actor: "clara.reyes@clinic.example (Doctor)");
        Assert.True(complete.Success);

        var saved = await _appointments.GetByIdAsync(appt.Id);
        Assert.NotNull(saved);
        Assert.Equal(AppointmentStatus.Completed, saved.Status);
        Assert.Equal(ClinicToday, saved.QueueDate);
        Assert.Equal(1, saved.QueueNumber);
        Assert.Equal(new DateTime(2026, 12, 14, 0, 50, 0, DateTimeKind.Utc), saved.ArrivedAtUtc);
        Assert.Equal(new DateTime(2026, 12, 14, 1, 5, 0, DateTimeKind.Utc), saved.ConsultationStartedAtUtc);

        var history = saved.StatusHistory.OrderBy(h => h.ChangedAtUtc).ToList();
        Assert.Equal(3, history.Count);
        Assert.Equal((AppointmentStatus.Confirmed, AppointmentStatus.Arrived), (history[0].FromStatus, history[0].ToStatus));
        Assert.Equal((AppointmentStatus.Arrived, AppointmentStatus.InConsultation), (history[1].FromStatus, history[1].ToStatus));
        Assert.Equal((AppointmentStatus.InConsultation, AppointmentStatus.Completed), (history[2].FromStatus, history[2].ToStatus));
    }

    [Fact]
    public async Task InvalidTransitions_AndEarlyNoShowOrWrongDayCheckIn_AreRejected()
    {
        var pendingToday = SeedAppointment(1, 1, ClinicToday, 9, 0, 9, 30, AppointmentStatus.Pending);
        var confirmedToday = SeedAppointment(2, 1, ClinicToday, 10, 0, 10, 30, AppointmentStatus.Confirmed);
        var confirmedTomorrow = SeedAppointment(3, 1, ClinicToday.AddDays(1), 10, 0, 10, 30, AppointmentStatus.Confirmed);
        await _db.SaveChangesAsync();

        // CheckIn rejected for Pending and for tomorrow's Confirmed appointment.
        Assert.False((await _appointments.CheckInAsync(pendingToday.Id)).Success);
        Assert.False((await _appointments.CheckInAsync(confirmedTomorrow.Id)).Success);

        // StartConsultation and Complete rejected from Confirmed (must check in / start first).
        Assert.False((await _appointments.StartConsultationAsync(confirmedToday.Id)).Success);
        Assert.False((await _appointments.CompleteAsync(confirmedToday.Id)).Success);

        // NoShow rejected before start + 15 min grace (10:14 Manila = 02:14 UTC).
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 2, 14, 0, TimeSpan.Zero));
        var earlyNoShow = await _appointments.MarkNoShowAsync(confirmedToday.Id);
        Assert.False(earlyNoShow.Success);
        Assert.Contains("grace period", earlyNoShow.Error, StringComparison.OrdinalIgnoreCase);

        // Once Checked In (Arrived): cannot Complete directly, cannot NoShow, cannot Cancel, cannot CheckIn again.
        Assert.True((await _appointments.CheckInAsync(confirmedToday.Id)).Success);
        Assert.False((await _appointments.CheckInAsync(confirmedToday.Id)).Success);
        Assert.False((await _appointments.CompleteAsync(confirmedToday.Id)).Success);
        Assert.False((await _appointments.CancelAsync(confirmedToday.Id)).Success);

        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 2, 30, 0, TimeSpan.Zero));
        Assert.False((await _appointments.MarkNoShowAsync(confirmedToday.Id)).Success);

        // Once InConsultation: cannot Start again, cannot NoShow, cannot Cancel.
        Assert.True((await _appointments.StartConsultationAsync(confirmedToday.Id)).Success);
        Assert.False((await _appointments.StartConsultationAsync(confirmedToday.Id)).Success);
        Assert.False((await _appointments.MarkNoShowAsync(confirmedToday.Id)).Success);
        Assert.False((await _appointments.CancelAsync(confirmedToday.Id)).Success);

        // Confirm another today visit and verify NoShow succeeds at exact start + 15 min (11:15 Manila = 03:15 UTC).
        var noShowCandidate = SeedAppointment(4, 2, ClinicToday, 11, 0, 11, 30, AppointmentStatus.Confirmed);
        await _db.SaveChangesAsync();

        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 3, 15, 0, TimeSpan.Zero));
        var validNoShow = await _appointments.MarkNoShowAsync(noShowCandidate.Id, actor: "staff@clinic.example (Staff)");
        Assert.True(validNoShow.Success);
        Assert.Equal(AppointmentStatus.NoShow, (await _appointments.GetByIdAsync(noShowCandidate.Id))!.Status);
    }

    [Fact]
    public async Task QueueNumbering_IsPerDoctorPerDay_InCheckInOrder_AndResetsAcrossManilaMidnight()
    {
        var dec14 = new DateOnly(2026, 12, 14);
        var dec15 = new DateOnly(2026, 12, 15);

        var doc1LateSlot = SeedAppointment(1, 1, dec14, 15, 0, 15, 30, AppointmentStatus.Confirmed);
        var doc1EarlySlot = SeedAppointment(2, 1, dec14, 9, 0, 9, 30, AppointmentStatus.Confirmed);
        var doc2Slot = SeedAppointment(3, 2, dec14, 10, 0, 10, 30, AppointmentStatus.Confirmed);
        var doc1Dec14Unchecked = SeedAppointment(4, 1, dec14, 16, 0, 16, 30, AppointmentStatus.Confirmed);
        var doc1Dec15Slot = SeedAppointment(5, 1, dec15, 9, 0, 9, 30, AppointmentStatus.Confirmed);
        await _db.SaveChangesAsync();

        // 2026-12-14 15:50 UTC == 2026-12-14 23:50 Asia/Manila (10 minutes before Manila midnight).
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 15, 50, 0, TimeSpan.Zero));

        // Check in 15:00 slot first -> Queue #1; then 09:00 slot -> Queue #2 (order of check-in!).
        Assert.True((await _appointments.CheckInAsync(doc1LateSlot.Id)).Success);
        Assert.True((await _appointments.CheckInAsync(doc1EarlySlot.Id)).Success);
        Assert.True((await _appointments.CheckInAsync(doc2Slot.Id)).Success);

        var d1First = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc1LateSlot.Id);
        var d1Second = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc1EarlySlot.Id);
        var d2First = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc2Slot.Id);

        Assert.Equal((dec14, 1), (d1First.QueueDate, d1First.QueueNumber));
        Assert.Equal((dec14, 2), (d1Second.QueueDate, d1Second.QueueNumber));
        Assert.Equal((dec14, 1), (d2First.QueueDate, d2First.QueueNumber));

        // Cross Manila midnight: 2026-12-14 16:05 UTC == 2026-12-15 00:05 Asia/Manila (still Dec 14 in UTC!).
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 16, 5, 0, TimeSpan.Zero));

        // Dec 14 appointment can no longer be checked in after Manila midnight.
        Assert.False((await _appointments.CheckInAsync(doc1Dec14Unchecked.Id)).Success);

        // Dec 15 appointment starts fresh at Queue #1 for Doctor 1 on Dec 15 Manila!
        Assert.True((await _appointments.CheckInAsync(doc1Dec15Slot.Id)).Success);
        var d1NextDay = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc1Dec15Slot.Id);
        Assert.Equal((dec15, 1), (d1NextDay.QueueDate, d1NextDay.QueueNumber));
    }

    [Fact]
    public async Task QueueBoard_ComputesWaitingTimes_LongestWait_AndDoctorScoping()
    {
        var p1 = SeedAppointment(1, 1, ClinicToday, 9, 0, 9, 30, AppointmentStatus.Confirmed);
        var p2 = SeedAppointment(2, 1, ClinicToday, 9, 30, 10, 0, AppointmentStatus.Confirmed);
        var p3 = SeedAppointment(3, 2, ClinicToday, 10, 0, 10, 30, AppointmentStatus.Confirmed);
        var p4Ready = SeedAppointment(4, 1, ClinicToday, 11, 0, 11, 30, AppointmentStatus.Confirmed);
        await _db.SaveChangesAsync();

        // Check in p1 at 08:50 Manila, p2 at 09:05 Manila, p3 (Doctor 2) at 09:10 Manila.
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 0, 50, 0, TimeSpan.Zero));
        Assert.True((await _appointments.CheckInAsync(p1.Id)).Success);
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 1, 5, 0, TimeSpan.Zero));
        Assert.True((await _appointments.CheckInAsync(p2.Id)).Success);
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 1, 10, 0, TimeSpan.Zero));
        Assert.True((await _appointments.CheckInAsync(p3.Id)).Success);

        // Evaluate board at 09:20 Manila (01:20 UTC): p1 waited 30m, p2 waited 15m, p3 waited 10m.
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 1, 20, 0, TimeSpan.Zero));
        var staffBoard = await _queueService.GetQueueBoardAsync();

        Assert.Equal(3, staffBoard.WaitingCount);
        Assert.Equal(0, staffBoard.InConsultationCount);
        Assert.Equal(30, staffBoard.LongestWaitMinutes);
        Assert.Equal("Liam Carter", staffBoard.LongestWaitPatientName);
        Assert.Single(staffBoard.ReadyToCheckInToday, a => a.Id == p4Ready.Id);

        var p1Item = staffBoard.WaitingList.Single(i => i.AppointmentId == p1.Id);
        var p2Item = staffBoard.WaitingList.Single(i => i.AppointmentId == p2.Id);
        Assert.Equal(30, p1Item.WaitingMinutes);
        Assert.True(p1Item.IsNextInLine);
        Assert.Equal(15, p2Item.WaitingMinutes);
        Assert.False(p2Item.IsNextInLine);

        // Doctor 1 scoped board excludes Doctor 2's patient and omits staff check-in list.
        var doc1Board = await _queueService.GetQueueBoardAsync(restrictToDoctorId: 1);
        Assert.Equal(2, doc1Board.WaitingCount);
        Assert.DoesNotContain(doc1Board.WaitingList, i => i.DoctorId == 2);
        Assert.Empty(doc1Board.ReadyToCheckInToday);

        // Move p1 to InConsultation at 09:20; advance to 09:25 -> p2 is now next in line with 20m wait.
        Assert.True((await _appointments.StartConsultationAsync(p1.Id)).Success);
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 1, 25, 0, TimeSpan.Zero));

        var afterStart = await _queueService.GetQueueBoardAsync(restrictToDoctorId: 1);
        Assert.Equal(1, afterStart.InConsultationCount);
        Assert.Equal(1, afterStart.WaitingCount);
        Assert.Equal(20, afterStart.LongestWaitMinutes);
        Assert.True(Assert.Single(afterStart.WaitingList).IsNextInLine);
        Assert.Equal(30, Assert.Single(afterStart.InConsultationList).WaitingMinutes);
    }

    [Fact]
    public async Task NextInLineNotification_SendsWhenPatientBecomesNext_AndFailureNeverBlocksTransition()
    {
        var p1 = SeedAppointment(1, 1, ClinicToday, 9, 0, 9, 30, AppointmentStatus.Confirmed);
        var p2 = SeedAppointment(2, 1, ClinicToday, 9, 30, 10, 0, AppointmentStatus.Confirmed);
        var p3 = SeedAppointment(3, 1, ClinicToday, 10, 0, 10, 30, AppointmentStatus.Confirmed);
        await _db.SaveChangesAsync();

        // Patient 1 checks in -> immediately next in line -> notified once.
        var c1 = await _appointments.CheckInAsync(p1.Id);
        Assert.True(c1.Success);
        Assert.Null(c1.Warning);
        var firstEmail = Assert.Single(_email.Sent);
        Assert.Equal("liam.carter@example.com", firstEmail.ToEmail);
        Assert.Contains("Next in Line", firstEmail.Subject);

        // Patient 2 checks in while Patient 1 is still waiting -> no duplicate email sent.
        Assert.True((await _appointments.CheckInAsync(p2.Id)).Success);
        Assert.Single(_email.Sent);

        // Patient 1 enters consultation -> Patient 2 becomes next in line -> notified!
        var s1 = await _appointments.StartConsultationAsync(p1.Id);
        Assert.True(s1.Success);
        Assert.Equal(2, _email.Sent.Count);
        Assert.Equal("maya.brooks@example.com", _email.Sent[1].ToEmail);

        // Simulate SMTP failure when Patient 3 checks in and Patient 2 starts consultation.
        Assert.True((await _appointments.CheckInAsync(p3.Id)).Success);
        _email.ThrowOnSend = true;

        var s2 = await _appointments.StartConsultationAsync(p2.Id);
        Assert.True(s2.Success);
        Assert.NotNull(s2.Warning);
        Assert.Equal(AppointmentStatus.InConsultation, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == p2.Id)).Status);
    }

    [Fact]
    public async Task QueueHandlers_EnforceStaffCheckInOnly_AndDoctorOwnership()
    {
        _db.Users.AddRange(
            new IdentityUser { Id = "u-doc1", UserName = "clara@clinic.example", Email = "clara@clinic.example" },
            new IdentityUser { Id = "u-p1", UserName = "liam@example.com", Email = "liam@example.com" });
        await _db.SaveChangesAsync();

        var doc1 = await _db.Doctors.SingleAsync(d => d.Id == 1);
        doc1.UserId = "u-doc1";
        var pat1 = await _db.Patients.SingleAsync(p => p.Id == 1);
        pat1.UserId = "u-p1";
        await _db.SaveChangesAsync();

        var doc1Appt = SeedAppointment(1, 1, ClinicToday, 9, 0, 9, 30, AppointmentStatus.Confirmed);
        var doc2Appt = SeedAppointment(2, 2, ClinicToday, 9, 0, 9, 30, AppointmentStatus.Confirmed);
        await _db.SaveChangesAsync();

        var staffPrincipal = MakePrincipal("u-staff", "staff@clinic.example", Roles.Staff);
        var doc1Principal = MakePrincipal("u-doc1", "clara@clinic.example", Roles.Doctor);
        var patientPrincipal = MakePrincipal("u-p1", "liam@example.com", Roles.Patient);

        var doc1QueuePage = AttachContext(new Pages.Queue.IndexModel(_queueService, _appointments, _doctorService), doc1Principal);
        var staffQueuePage = AttachContext(new Pages.Queue.IndexModel(_queueService, _appointments, _doctorService), staffPrincipal);
        var patientQueuePage = AttachContext(new Pages.Queue.IndexModel(_queueService, _appointments, _doctorService), patientPrincipal);

        // Only Staff/Admin can Check In; Doctor and Patient get Forbid.
        Assert.IsType<ForbidResult>(await doc1QueuePage.OnPostCheckInAsync(doc1Appt.Id));
        Assert.IsType<ForbidResult>(await patientQueuePage.OnPostCheckInAsync(doc1Appt.Id));
        Assert.IsType<RedirectToPageResult>(await staffQueuePage.OnPostCheckInAsync(doc1Appt.Id));
        Assert.IsType<RedirectToPageResult>(await staffQueuePage.OnPostCheckInAsync(doc2Appt.Id));

        // Doctor 1 cannot start or complete Doctor 2's appointment.
        Assert.IsType<ForbidResult>(await doc1QueuePage.OnPostStartConsultationAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await doc1QueuePage.OnPostCompleteAsync(doc2Appt.Id));
        Assert.IsType<ForbidResult>(await doc1QueuePage.OnPostMarkNoShowAsync(doc2Appt.Id));

        // Doctor 1 can start and complete own appointment; Patient cannot.
        Assert.IsType<ForbidResult>(await patientQueuePage.OnPostStartConsultationAsync(doc1Appt.Id));
        Assert.IsType<RedirectToPageResult>(await doc1QueuePage.OnPostStartConsultationAsync(doc1Appt.Id));
        Assert.IsType<RedirectToPageResult>(await doc1QueuePage.OnPostCompleteAsync(doc1Appt.Id));

        Assert.Equal(AppointmentStatus.Completed, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc1Appt.Id)).Status);
        Assert.Equal(AppointmentStatus.Arrived, (await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == doc2Appt.Id)).Status);

        // Doctor cannot check in via Details page handler either.
        var doc1Details = AttachContext(
            new Pages.Appointments.DetailsModel(_appointments, _patientService, _clock, _doctorService),
            doc1Principal);
        Assert.IsType<ForbidResult>(await doc1Details.OnPostCheckInAsync(doc1Appt.Id));
    }

    private Appointment SeedAppointment(
        int patientId,
        int doctorId,
        DateOnly date,
        int startH,
        int startM,
        int endH,
        int endM,
        AppointmentStatus status)
    {
        var appt = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = patientId,
            DoctorId = doctorId,
            ClinicServiceId = 1,
            StartTime = date.ToDateTime(new TimeOnly(startH, startM)),
            EndTime = date.ToDateTime(new TimeOnly(endH, endM)),
            Reason = "Routine clinic visit",
            Status = status,
            CreatedAt = _clock.UtcNow
        };
        _db.Appointments.Add(appt);
        return appt;
    }

    private static ClaimsPrincipal MakePrincipal(string id, string email, string role) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, id),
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
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class ConfigurableEmailService : IEmailService
    {
        public bool ThrowOnSend { get; set; }
        public List<(string ToEmail, string ToName, string Subject, string Body)> Sent { get; } = [];

        public Task SendAsync(
            string toEmail,
            string toName,
            string subject,
            string body,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnSend)
            {
                throw new InvalidOperationException("Simulated SMTP failure.");
            }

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
