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

public class GroupSessionTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly FakeTimeProvider _timeProvider;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly RecordingEmailService _email;
    private readonly ClinicServiceCatalog _catalog;
    private readonly AvailabilityService _availability;
    private readonly AppointmentService _appointments;
    private readonly GroupSessionService _groupSessions;
    private readonly WaitlistService _waitlist;
    private readonly CalendarService _calendar;
    private readonly QueueService _queue;
    private readonly PatientService _patients;
    private readonly DoctorService _doctors;
    private readonly DoctorAccountService _doctorAccounts;

    // Monday 2026-12-14 08:00 Asia/Manila (00:00 UTC)
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly DateOnly Tomorrow = new(2026, 12, 15);

    public GroupSessionTests()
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
        services.AddScoped<NotificationService>();
        services.AddScoped<ClinicServiceCatalog>();
        services.AddScoped<ServiceBookingRuleService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<WaitlistService>();
        services.AddScoped<CalendarService>();
        services.AddScoped<QueueService>();
        services.AddScoped<PatientService>();
        services.AddScoped<DoctorService>();
        services.AddScoped<StaffService>();
        services.AddScoped<DoctorAccountService>();
        services.AddScoped<AppointmentService>();
        services.AddScoped<GroupSessionService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();
        IdentitySeeder.SeedAsync(_provider).GetAwaiter().GetResult();

        // Link Patient 1 (Liam) + add dependent Leo, and link Patient 2 (Maya).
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
        _availability = _provider.GetRequiredService<AvailabilityService>();
        _appointments = _provider.GetRequiredService<AppointmentService>();
        _groupSessions = _provider.GetRequiredService<GroupSessionService>();
        _waitlist = _provider.GetRequiredService<WaitlistService>();
        _calendar = _provider.GetRequiredService<CalendarService>();
        _queue = _provider.GetRequiredService<QueueService>();
        _patients = _provider.GetRequiredService<PatientService>();
        _doctors = _provider.GetRequiredService<DoctorService>();
        _doctorAccounts = _provider.GetRequiredService<DoctorAccountService>();
    }

    [Fact]
    public async Task Capacity_OneSeatPerPatient_Dependents_AndFullWaitlist_WorkEndToEnd()
    {
        var dependent = await _db.Patients.SingleAsync(p => p.GuardianUserId == "user-p1");
        var groupSvc = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Diabetes Nutrition Workshop",
            DurationMinutes = 60,
            IsActive = true,
            IsGroupService = true,
            ApprovalMode = ServiceApprovalMode.AutoConfirm
        })).Service!;

        var created = await _groupSessions.CreateSessionAsync(new CreateGroupSessionRequest(
            DoctorId: 1,
            ClinicServiceId: groupSvc.Id,
            StartTime: Tomorrow.ToDateTime(new TimeOnly(9, 0)),
            Capacity: 2));
        Assert.True(created.Success);
        var sessionId = created.SessionId!.Value;

        // Seat 1: Patient 1 succeeds.
        var seat1 = await _groupSessions.BookSeatAsync(sessionId, patientId: 1, "Nutrition planning", isPatientActor: true);
        Assert.True(seat1.Success);
        Assert.Equal(AppointmentStatus.Confirmed, seat1.ResultingStatus);

        // Duplicate seat for Patient 1 -> blocked ("one seat per patient per session").
        var dupSeat = await _groupSessions.BookSeatAsync(sessionId, patientId: 1, "Second seat", isPatientActor: true);
        Assert.False(dupSeat.Success);
        Assert.Contains("already has a seat", dupSeat.Error, StringComparison.OrdinalIgnoreCase);

        // Seat 2: Dependent Leo (separate patient record) succeeds -> session is now full (2 of 2).
        var seat2 = await _groupSessions.BookSeatAsync(sessionId, patientId: dependent.Id, "Child meal tips", isPatientActor: true);
        Assert.True(seat2.Success);

        var details = await _groupSessions.GetSessionDetailsAsync(sessionId);
        Assert.NotNull(details);
        Assert.True(details.Summary.IsFull);
        Assert.Equal("2 of 2", details.Summary.SeatCountLabel);

        // Seat 3: Patient 2 blocked because session is full.
        var seat3 = await _groupSessions.BookSeatAsync(sessionId, patientId: 2, "Want to attend", isPatientActor: true);
        Assert.False(seat3.Success);
        Assert.Contains("full", seat3.Error, StringComparison.OrdinalIgnoreCase);

        // Patient 2 joins waitlist for the full group session.
        var joined = await _waitlist.JoinGroupSessionWaitlistAsync(patientId: 2, sessionId: sessionId, "Notify if seat opens");
        Assert.True(joined.Success);

        // Cancelling Seat 1 frees a seat and notifies waitlisted Patient 2.
        _email.SentMessages.Clear();
        var cancelSeat1 = await _appointments.CancelAsync(seat1.AppointmentId!.Value, isPatientActor: false, actor: "staff@clinic.example (Staff)");
        Assert.True(cancelSeat1.Success);
        Assert.Contains(_email.SentMessages, m => m.ToEmail == "maya.brooks@example.com" && m.Subject.Contains("Slot Opened", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ConcurrentBookings_ForLastSeat_ProduceExactlyOneBooking()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"clinic-group-concurrency-{Guid.NewGuid():N}.db");
        try
        {
            var connStr = $"Data Source={tempDbPath};Default Timeout=10";
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connStr).Options;

            int sessionId;
            await using (var setupDb = new AppDbContext(options))
            {
                await setupDb.Database.EnsureCreatedAsync();
                var clock = ClinicClock.Create(new FakeTimeProvider(FixedUtcNow));
                var catalog = new ClinicServiceCatalog(setupDb);
                var groupSvc = (await catalog.CreateAsync(new ClinicService
                {
                    Name = "Prenatal Class",
                    DurationMinutes = 60,
                    IsActive = true,
                    IsGroupService = true,
                    ApprovalMode = ServiceApprovalMode.AutoConfirm
                })).Service!;

                var avail = new AvailabilityService(setupDb, clock);
                var svc = new GroupSessionService(setupDb, avail, new RecordingEmailService(), clock, NullLogger<GroupSessionService>.Instance);
                var created = await svc.CreateSessionAsync(new CreateGroupSessionRequest(1, groupSvc.Id, Tomorrow.ToDateTime(new TimeOnly(10, 0)), Capacity: 2));
                Assert.True(created.Success);
                sessionId = created.SessionId!.Value;

                // Fill 1 of 2 seats so only 1 seat remains.
                var first = await svc.BookSeatAsync(sessionId, patientId: 1, "First attendee", isPatientActor: true);
                Assert.True(first.Success);
            }

            async Task<AppointmentResult> AttemptBookAsync(int patientId)
            {
                await using var db = new AppDbContext(options);
                var clock = ClinicClock.Create(new FakeTimeProvider(FixedUtcNow));
                var avail = new AvailabilityService(db, clock);
                var svc = new GroupSessionService(db, avail, new RecordingEmailService(), clock, NullLogger<GroupSessionService>.Instance);
                return await svc.BookSeatAsync(sessionId, patientId, $"Concurrent attendee {patientId}", isPatientActor: true);
            }

            // Two simultaneous requests race for the last remaining seat.
            var results = await Task.WhenAll(AttemptBookAsync(2), AttemptBookAsync(3));
            Assert.Equal(1, results.Count(r => r.Success));
            Assert.Equal(1, results.Count(r => !r.Success));

            await using var verifyDb = new AppDbContext(options);
            var totalSeats = await verifyDb.Appointments.CountAsync(a => a.GroupSessionId == sessionId && a.Status != AppointmentStatus.Cancelled);
            Assert.Equal(2, totalSeats);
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
    public async Task OverlapRules_CalendarSeatCount_AndQueuePerSeat_BehaveAsSpecified()
    {
        var groupSvc = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Wellness Group",
            DurationMinutes = 60,
            IsActive = true,
            IsGroupService = true,
            ApprovalMode = ServiceApprovalMode.AutoConfirm
        })).Service!;

        // Schedule a group session for Doctor 1 on Today at 11:00–12:00 (capacity 5).
        var sessionRes = await _groupSessions.CreateSessionAsync(new CreateGroupSessionRequest(
            DoctorId: 1,
            ClinicServiceId: groupSvc.Id,
            StartTime: Today.ToDateTime(new TimeOnly(11, 0)),
            Capacity: 5));
        Assert.True(sessionRes.Success);
        var sessionId = sessionRes.SessionId!.Value;

        // 1. Even with 0 seats, the session blocks Doctor 1's individual slots & individual bookings during 11:00–12:00.
        var slots = await _availability.GetBookableSlotsAsync(1, Today, 30, clinicServiceId: 1, isPatientActor: true);
        Assert.True(slots.IsAvailable);
        Assert.DoesNotContain(slots.Slots, s => AvailabilityService.Overlaps(s.Start, s.End, Today.ToDateTime(new TimeOnly(11, 0)), Today.ToDateTime(new TimeOnly(12, 0))));

        var overlappingIndiv = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 3,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = Today.ToDateTime(new TimeOnly(11, 15)),
            EndTime = Today.ToDateTime(new TimeOnly(11, 45)),
            Reason = "Individual overlap"
        }, isPatientActor: false);
        Assert.False(overlappingIndiv.Success);
        Assert.True(overlappingIndiv.IsConflict);

        // 2. Patient overlap still applies: Patient 2 has an individual visit with Doctor 2 at 11:30–12:00 -> blocked from joining session!
        var p2Other = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 2,
            DoctorId = 2,
            ClinicServiceId = 1,
            StartTime = Today.ToDateTime(new TimeOnly(11, 30)),
            EndTime = Today.ToDateTime(new TimeOnly(12, 0)),
            Reason = "Doctor 2 visit"
        }, isPatientActor: false);
        Assert.True(p2Other.Success);

        var p2Blocked = await _groupSessions.BookSeatAsync(sessionId, patientId: 2, "Overlaps my other visit", isPatientActor: true);
        Assert.False(p2Blocked.Success);
        Assert.True(p2Blocked.IsConflict);

        // 3. Two patients book seats in the SAME session (doctor overlap treats all seats as one single block).
        var seatA = await _groupSessions.BookSeatAsync(sessionId, patientId: 1, "Attendee A", isPatientActor: false);
        var seatB = await _groupSessions.BookSeatAsync(sessionId, patientId: 3, "Attendee B", isPatientActor: false);
        Assert.True(seatA.Success);
        Assert.True(seatB.Success);

        // 4. Calendar shows the session as one block with seat count "2 of 5" (and not stacked individual appointments).
        var cal = await _calendar.GetCalendarAsync(CalendarViewMode.Day, Today);
        var doc1Col = Assert.Single(cal.Columns, c => c.DoctorId == 1);
        var calSession = Assert.Single(doc1Col.Sessions);
        Assert.Equal("2 of 5", calSession.SeatCountLabel);
        Assert.DoesNotContain(doc1Col.Appointments, a => a.Id == seatA.AppointmentId || a.Id == seatB.AppointmentId);

        // 5. Queue board lists each checked-in seat as its own appointment!
        Assert.True((await _appointments.CheckInAsync(seatA.AppointmentId!.Value, "staff@clinic.example (Staff)")).Success);
        Assert.True((await _appointments.CheckInAsync(seatB.AppointmentId!.Value, "staff@clinic.example (Staff)")).Success);

        var queueBoard = await _queue.GetQueueBoardAsync(restrictToDoctorId: 1);
        Assert.Equal(2, queueBoard.WaitingCount);
        Assert.Contains(queueBoard.WaitingList, q => q.AppointmentId == seatA.AppointmentId);
        Assert.Contains(queueBoard.WaitingList, q => q.AppointmentId == seatB.AppointmentId);
    }

    [Fact]
    public async Task CancelSession_CancelsAllSeats_NotifiesAttendees_AndFreesDoctorTime()
    {
        var dependent = await _db.Patients.SingleAsync(p => p.GuardianUserId == "user-p1");
        var groupSvc = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Asthma Education",
            DurationMinutes = 60,
            IsActive = true,
            IsGroupService = true,
            ApprovalMode = ServiceApprovalMode.AutoConfirm
        })).Service!;

        var sessionRes = await _groupSessions.CreateSessionAsync(new CreateGroupSessionRequest(
            DoctorId: 1,
            ClinicServiceId: groupSvc.Id,
            StartTime: Tomorrow.ToDateTime(new TimeOnly(14, 0)),
            Capacity: 6));
        Assert.True(sessionRes.Success);
        var sessionId = sessionRes.SessionId!.Value;

        var seat1 = await _groupSessions.BookSeatAsync(sessionId, patientId: 2, "Maya seat", isPatientActor: true);
        var seat2 = await _groupSessions.BookSeatAsync(sessionId, patientId: dependent.Id, "Leo seat", isPatientActor: true);
        Assert.True(seat1.Success);
        Assert.True(seat2.Success);

        // Empty cancellation reason rejected.
        Assert.False((await _groupSessions.CancelSessionAsync(sessionId, "   ", "staff@clinic.example (Staff)")).Success);

        _email.SentMessages.Clear();
        var cancelRes = await _groupSessions.CancelSessionAsync(sessionId, "Clinic emergency", "staff@clinic.example (Staff)");
        Assert.True(cancelRes.Success);
        Assert.Equal(2, cancelRes.CancelledSeatCount);

        // Both seats are Cancelled with history notes, and both recipients (Maya + Leo's guardian Liam) were notified.
        var appts = await _db.Appointments
            .AsNoTracking()
            .Include(a => a.StatusHistory)
            .Where(a => a.GroupSessionId == sessionId)
            .ToListAsync();
        Assert.All(appts, a =>
        {
            Assert.Equal(AppointmentStatus.Cancelled, a.Status);
            Assert.Contains(a.StatusHistory, h => h.Action == "Group Session Cancelled" && h.Notes!.Contains("Clinic emergency"));
        });

        Assert.Contains(_email.SentMessages, m => m.ToEmail == "maya.brooks@example.com" && m.Subject.Contains("Group Session Cancelled"));
        Assert.Contains(_email.SentMessages, m => m.ToEmail == "liam.carter@example.com" && m.Subject.Contains("Group Session Cancelled"));

        // Doctor 1's 14:00 slot is now free again for an individual appointment!
        var freedIndiv = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 3,
            DoctorId = 1,
            ClinicServiceId = 1,
            StartTime = Tomorrow.ToDateTime(new TimeOnly(14, 0)),
            EndTime = Tomorrow.ToDateTime(new TimeOnly(14, 30)),
            Reason = "Booked after group cancelled"
        }, isPatientActor: false);
        Assert.True(freedIndiv.Success);
    }

    [Fact]
    public async Task Permissions_RestrictCreateCancelRosterAndPatientTampering()
    {
        // Only Admin or Staff can access /GroupSessions/Create.
        var createAttr = typeof(Pages.GroupSessions.CreateModel).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(createAttr);
        Assert.Equal(Roles.AdminOrStaff, createAttr.Roles);

        var doc2User = (await _doctorAccounts.CreateAsync(2, "marcus.chen@clinic.example", "Doctor#Pass1")).User!;
        var groupSvc = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Heart Health Talk",
            DurationMinutes = 60,
            IsActive = true,
            IsGroupService = true
        })).Service!;

        var sessionId = (await _groupSessions.CreateSessionAsync(
            new CreateGroupSessionRequest(1, groupSvc.Id, Tomorrow.ToDateTime(new TimeOnly(9, 0)), 5))).SessionId!.Value;
        await _groupSessions.BookSeatAsync(sessionId, patientId: 2, "Maya seat", isPatientActor: false);

        var patient1Principal = MakePrincipal("user-p1", "liam.carter@example.com", Roles.Patient);
        var doc2Principal = MakePrincipal(doc2User.Id, doc2User.Email!, Roles.Doctor);

        // Patient cannot cancel session or book using tampered SelectedPatientId = 2 (Maya).
        var patientPage = AttachContext(
            new Pages.GroupSessions.DetailsModel(_groupSessions, _patients, _doctors, _waitlist, _clock),
            patient1Principal);
        patientPage.CancellationReason = "Unauthorized cancel";
        Assert.IsType<ForbidResult>(await patientPage.OnPostCancelSessionAsync(sessionId));

        patientPage.SelectedPatientId = 2; // Tampered to another patient!
        patientPage.Reason = "Tampered seat";
        Assert.IsType<ForbidResult>(await patientPage.OnPostBookSeatAsync(sessionId));

        // Doctor 2 cannot cancel session, cannot book seat, and cannot view Doctor 1's attendee roster!
        var doc2Page = AttachContext(
            new Pages.GroupSessions.DetailsModel(_groupSessions, _patients, _doctors, _waitlist, _clock),
            doc2Principal);
        Assert.IsType<PageResult>(await doc2Page.OnGetAsync(sessionId));
        Assert.False(doc2Page.CanViewRoster);
        Assert.Empty(doc2Page.VisibleSeats);
        Assert.IsType<ForbidResult>(await doc2Page.OnPostCancelSessionAsync(sessionId));
        Assert.IsType<ForbidResult>(await doc2Page.OnPostBookSeatAsync(sessionId));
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
}
