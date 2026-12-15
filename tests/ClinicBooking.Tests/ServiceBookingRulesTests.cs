using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Tests;

public class ServiceBookingRulesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _fakeTime;
    private readonly ClinicClock _clock;
    private readonly RecordingEmailService _email;
    private readonly ClinicServiceCatalog _catalog;
    private readonly ServiceBookingRuleService _ruleService;
    private readonly ScheduleService _scheduleService;
    private readonly AvailabilityService _availability;
    private readonly AppointmentService _appointments;

    // Monday 2026-12-14 08:00 Asia/Manila (00:00 UTC)
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly DateOnly Tomorrow = new(2026, 12, 15);
    private static readonly DateOnly NextMonday = new(2026, 12, 21);

    public ServiceBookingRulesTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        // Add guardian user + dependent under Patient 1 (Liam).
        _db.Users.Add(new IdentityUser { Id = "user-p1", UserName = "liam.carter@example.com", Email = "liam.carter@example.com" });
        _db.SaveChanges();

        var liam = _db.Patients.Single(p => p.Id == 1);
        liam.UserId = "user-p1";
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

        _fakeTime = new FakeTimeProvider(FixedUtcNow);
        _clock = ClinicClock.Create(_fakeTime);
        _email = new RecordingEmailService();
        _catalog = new ClinicServiceCatalog(_db);
        _ruleService = new ServiceBookingRuleService(_db, _clock);
        _scheduleService = new ScheduleService(_db, _clock);
        _availability = new AvailabilityService(
            _db,
            _clock,
            _scheduleService,
            Options.Create(new ClinicOptions
            {
                MinimumNoticeMinutes = 120,
                BookingWindowDays = 60,
                SlotIntervalMinutes = 15
            }),
            _ruleService);
        _appointments = new AppointmentService(
            _db,
            _availability,
            _email,
            _clock,
            NullLogger<AppointmentService>.Instance,
            bookingRuleService: _ruleService);
    }

    [Fact]
    public async Task ExistingServices_DefaultsReproduceCurrentBehavior()
    {
        var general = await _catalog.GetByIdAsync(1);
        Assert.NotNull(general);
        Assert.Equal(ServiceAudience.Anyone, general.Audience);
        Assert.Equal(ServiceApprovalMode.StaffApproval, general.ApprovalMode);
        Assert.True(general.AllowPatientSelfBooking);
        Assert.Null(general.MinimumNoticeMinutesOverride);
        Assert.Null(general.MaxAdvanceDaysOverride);
        Assert.Null(general.MaxActiveBookingsPerPatient);
        Assert.Empty(general.ServiceDoctors);

        // Patient booking default service -> starts Pending and sends request email.
        var booked = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Routine check"),
            isPatientActor: true);
        Assert.True(booked.Success);
        Assert.Equal(AppointmentStatus.Pending, booked.ResultingStatus);

        var msg = Assert.Single(_email.SentMessages);
        Assert.Contains("Request Received", msg.Subject);
    }

    [Fact]
    public async Task AudienceRule_EnforcesNewAndReturning_AndEvaluatesDependentsSeparately()
    {
        var dependent = await _db.Patients.SingleAsync(p => p.GuardianUserId == "user-p1");

        // Liam (Patient 1) has a Completed visit; Maya (Patient 2) has only a Confirmed visit; Leo (dependent) has none.
        _db.Appointments.AddRange(
            new Appointment
            {
                BookingReference = AppointmentService.GenerateBookingReference(),
                PatientId = 1,
                DoctorId = 1,
                ClinicServiceId = 1,
                StartTime = Today.AddDays(-5).ToDateTime(new TimeOnly(9, 0)),
                EndTime = Today.AddDays(-5).ToDateTime(new TimeOnly(9, 30)),
                Reason = "Past completed visit",
                Status = AppointmentStatus.Completed,
                CreatedAt = _clock.UtcNow
            },
            new Appointment
            {
                BookingReference = AppointmentService.GenerateBookingReference(),
                PatientId = 2,
                DoctorId = 1,
                ClinicServiceId = 1,
                StartTime = Today.AddDays(3).ToDateTime(new TimeOnly(9, 0)),
                EndTime = Today.AddDays(3).ToDateTime(new TimeOnly(9, 30)),
                Reason = "Future confirmed visit",
                Status = AppointmentStatus.Confirmed,
                CreatedAt = _clock.UtcNow
            });
        await _db.SaveChangesAsync();

        var newOnly = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "New Patient Intake",
            DurationMinutes = 30,
            IsActive = true,
            Audience = ServiceAudience.NewPatientsOnly
        })).Service!;

        var returningOnly = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Returning Follow-Up",
            DurationMinutes = 15,
            IsActive = true,
            Audience = ServiceAudience.ReturningPatientsOnly
        })).Service!;

        // Liam (returning) blocked from NewPatientsOnly (slots + booking), allowed for ReturningPatientsOnly.
        var liamNewSlots = await _availability.GetBookableSlotsAsync(1, Tomorrow, 30, patientId: 1, clinicServiceId: newOnly.Id, isPatientActor: true);
        Assert.False(liamNewSlots.IsAvailable);
        Assert.True(liamNewSlots.IsRuleBlocked);
        Assert.Contains("new patients only", liamNewSlots.Message, StringComparison.OrdinalIgnoreCase);

        var liamNewBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, newOnly.Id, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Intake"),
            isPatientActor: true);
        Assert.False(liamNewBook.Success);

        var liamReturningBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, returningOnly.Id, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Follow-up"),
            isPatientActor: true);
        Assert.True(liamReturningBook.Success);

        // Maya (no Completed visit yet) blocked from ReturningPatientsOnly.
        var mayaReturningSlots = await _availability.GetBookableSlotsAsync(1, Tomorrow, 15, patientId: 2, clinicServiceId: returningOnly.Id, isPatientActor: true);
        Assert.False(mayaReturningSlots.IsAvailable);
        Assert.True(mayaReturningSlots.IsRuleBlocked);

        // Leo (dependent under returning guardian Liam) is evaluated on his OWN patient record -> treated as NEW!
        var leoReturningSlots = await _availability.GetBookableSlotsAsync(1, Tomorrow, 15, patientId: dependent.Id, clinicServiceId: returningOnly.Id, isPatientActor: true);
        Assert.False(leoReturningSlots.IsAvailable);
        Assert.True(leoReturningSlots.IsRuleBlocked);

        var leoNewBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(dependent.Id, 1, newOnly.Id, Tomorrow.ToDateTime(new TimeOnly(10, 0)), "First visit for Leo"),
            isPatientActor: true);
        Assert.True(leoNewBook.Success);
    }

    [Fact]
    public async Task AllowedDoctors_NoticeOverrides_AutoConfirm_SelfBooking_AndActiveLimit_AreEnforced()
    {
        var dependent = await _db.Patients.SingleAsync(p => p.GuardianUserId == "user-p1");

        // 1. Restricted doctors + AutoConfirm + MaxActiveBookingsPerPatient = 1.
        var specialtySvc = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Derm Screening",
            DurationMinutes = 30,
            IsActive = true,
            ApprovalMode = ServiceApprovalMode.AutoConfirm,
            MaxActiveBookingsPerPatient = 1
        }, doctorIds: [3])).Service!;

        // Doctor 1 does not offer Derm Screening (slots + booking blocked).
        var wrongDocSlots = await _availability.GetBookableSlotsAsync(1, Tomorrow, 30, patientId: 1, clinicServiceId: specialtySvc.Id, isPatientActor: true);
        Assert.False(wrongDocSlots.IsAvailable);
        Assert.True(wrongDocSlots.IsRuleBlocked);
        Assert.Contains("does not offer", wrongDocSlots.Message, StringComparison.OrdinalIgnoreCase);

        var wrongDocBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, specialtySvc.Id, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Skin check"),
            isPatientActor: true);
        Assert.False(wrongDocBook.Success);

        // Doctor 3 offers it -> patient booking Auto-Confirms immediately AND sends confirmation email.
        var autoBooked = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 3, specialtySvc.Id, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Skin check"),
            isPatientActor: true);
        Assert.True(autoBooked.Success);
        Assert.Equal(AppointmentStatus.Confirmed, autoBooked.ResultingStatus);
        var savedAuto = await _db.Appointments.AsNoTracking().SingleAsync(a => a.Id == autoBooked.AppointmentId!.Value);
        Assert.Equal(AppointmentStatus.Confirmed, savedAuto.Status);
        Assert.Contains(_email.SentMessages, m => m.Subject.Contains("Confirmed", StringComparison.OrdinalIgnoreCase));

        // Second active booking for Patient 1 on same service -> blocked by MaxActiveBookingsPerPatient = 1.
        var limitSlots = await _availability.GetBookableSlotsAsync(3, Tomorrow.AddDays(1), 30, patientId: 1, clinicServiceId: specialtySvc.Id, isPatientActor: true);
        Assert.False(limitSlots.IsAvailable);
        Assert.True(limitSlots.IsRuleBlocked);
        Assert.Contains("maximum of 1 active booking", limitSlots.Message, StringComparison.OrdinalIgnoreCase);

        var limitBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 3, specialtySvc.Id, Tomorrow.AddDays(1).ToDateTime(new TimeOnly(9, 0)), "Second booking"),
            isPatientActor: true);
        Assert.False(limitBook.Success);

        // Dependent has separate active-booking count -> allowed!
        var dependentBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(dependent.Id, 3, specialtySvc.Id, Tomorrow.AddDays(1).ToDateTime(new TimeOnly(10, 0)), "Leo skin check"),
            isPatientActor: true);
        Assert.True(dependentBook.Success);

        // 2. Notice and Max Advance Days overrides (min notice = 24h = 1440 min, max advance = 5 days).
        var strictWindowSvc = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Pre-Op Clearance",
            DurationMinutes = 30,
            IsActive = true,
            MinimumNoticeMinutesOverride = 1440,
            MaxAdvanceDaysOverride = 5
        })).Service!;

        // Today at 11:00 is only 3 hours away (< 24h) -> no slots today and booking rejected.
        var todaySlots = await _availability.GetBookableSlotsAsync(1, Today, 30, patientId: 2, clinicServiceId: strictWindowSvc.Id, isPatientActor: true);
        Assert.False(todaySlots.IsAvailable);
        Assert.Contains("24 hours", todaySlots.Message, StringComparison.OrdinalIgnoreCase);

        var tooSoonBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(2, 1, strictWindowSvc.Id, Today.ToDateTime(new TimeOnly(11, 0)), "Too soon"),
            isPatientActor: true);
        Assert.False(tooSoonBook.Success);

        // 7 days ahead (NextMonday) exceeds MaxAdvanceDaysOverride = 5 -> blocked.
        var tooFarSlots = await _availability.GetBookableSlotsAsync(1, NextMonday, 30, patientId: 2, clinicServiceId: strictWindowSvc.Id, isPatientActor: true);
        Assert.False(tooFarSlots.IsAvailable);
        Assert.True(tooFarSlots.IsRuleBlocked);
        Assert.Contains("5 days", tooFarSlots.Message, StringComparison.OrdinalIgnoreCase);

        // Tomorrow at 09:00 is 25h away and within 5 days -> succeeds!
        var validWindowBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(2, 1, strictWindowSvc.Id, Tomorrow.ToDateTime(new TimeOnly(9, 0)), "Clearance"),
            isPatientActor: true);
        Assert.True(validWindowBook.Success);

        // 3. Patient self-booking OFF -> blocked for patient, allowed for staff.
        var staffOnlySvc = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Minor Procedure",
            DurationMinutes = 45,
            IsActive = true,
            AllowPatientSelfBooking = false
        })).Service!;

        var patientSelfSlots = await _availability.GetBookableSlotsAsync(2, Tomorrow, 45, patientId: 2, clinicServiceId: staffOnlySvc.Id, isPatientActor: true);
        Assert.False(patientSelfSlots.IsAvailable);
        Assert.True(patientSelfSlots.IsRuleBlocked);
        Assert.Contains("only be booked by clinic staff", patientSelfSlots.Message, StringComparison.OrdinalIgnoreCase);

        var patientSelfBook = await _appointments.BookSlotAsync(
            new SlotBookingRequest(2, 2, staffOnlySvc.Id, Tomorrow.ToDateTime(new TimeOnly(11, 0)), "Procedure"),
            isPatientActor: true);
        Assert.False(patientSelfBook.Success);

        var staffBook = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 2,
            DoctorId = 2,
            ClinicServiceId = staffOnlySvc.Id,
            StartTime = Tomorrow.ToDateTime(new TimeOnly(11, 0)),
            EndTime = Tomorrow.ToDateTime(new TimeOnly(11, 45)),
            Reason = "Staff scheduled procedure"
        }, isPatientActor: false, actor: "staff@clinic.example (Staff)");
        Assert.True(staffBook.Success);
    }

    [Fact]
    public async Task StaffOverride_RequiresReason_SavesInStatusHistory_AndNeverAllowsPatientOrDoctorOverride()
    {
        var restrictedSvc = (await _catalog.CreateAsync(new ClinicService
        {
            Name = "Returning Urgent Check",
            DurationMinutes = 30,
            IsActive = true,
            Audience = ServiceAudience.ReturningPatientsOnly,
            MinimumNoticeMinutesOverride = 1440
        }, doctorIds: [1])).Service!;

        // Patient 1 has NO completed visits and slot is only 3h away (< 24h).
        // 1. Staff without override reason -> blocked.
        var staffNoReason = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = restrictedSvc.Id,
            StartTime = Today.ToDateTime(new TimeOnly(11, 0)),
            EndTime = Today.ToDateTime(new TimeOnly(11, 30)),
            Reason = "Urgent check"
        }, isPatientActor: false, actor: "staff@clinic.example (Staff)", ruleOverrideReason: null);
        Assert.False(staffNoReason.Success);
        Assert.Contains("override reason", staffNoReason.Error, StringComparison.OrdinalIgnoreCase);

        // 2. Patient passing an override reason -> still blocked (patients cannot override).
        var patientAttempt = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, restrictedSvc.Id, Today.ToDateTime(new TimeOnly(11, 0)), "Urgent check"),
            isPatientActor: true,
            ruleOverrideReason: "Trying to override");
        Assert.False(patientAttempt.Success);

        // 3. Staff trying to override ineligible doctor (Doctor 2) with a reason -> still blocked.
        var staffWrongDoctor = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 1,
            DoctorId = 2,
            ClinicServiceId = restrictedSvc.Id,
            StartTime = Tomorrow.ToDateTime(new TimeOnly(11, 0)),
            EndTime = Tomorrow.ToDateTime(new TimeOnly(11, 30)),
            Reason = "Wrong doctor"
        }, isPatientActor: false, actor: "staff@clinic.example (Staff)", ruleOverrideReason: "Trying to override doctor");
        Assert.False(staffWrongDoctor.Success);
        Assert.Contains("does not offer", staffWrongDoctor.Error, StringComparison.OrdinalIgnoreCase);

        // 4. Staff with valid override reason on Doctor 1 -> succeeds and records reason in AppointmentStatusHistory!
        var staffWithReason = await _appointments.CreateAsync(new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            ClinicServiceId = restrictedSvc.Id,
            StartTime = Today.ToDateTime(new TimeOnly(11, 0)),
            EndTime = Today.ToDateTime(new TimeOnly(11, 30)),
            Reason = "Urgent referral"
        }, isPatientActor: false, actor: "staff@clinic.example (Staff)", ruleOverrideReason: "Transferred chart approved by head nurse");
        Assert.True(staffWithReason.Success);

        var history = await _db.AppointmentStatusHistories
            .AsNoTracking()
            .Where(h => h.AppointmentId == staffWithReason.AppointmentId!.Value)
            .ToListAsync();
        var entry = Assert.Single(history);
        Assert.Contains("Transferred chart approved by head nurse", entry.Notes);
        Assert.Contains("audience", entry.Notes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("notice", entry.Notes, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _db.Dispose();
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
}
