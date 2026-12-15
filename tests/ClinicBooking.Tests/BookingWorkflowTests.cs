using System.Text.RegularExpressions;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Tests;

public class BookingWorkflowTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _fakeTime;
    private readonly ClinicClock _clock;
    private readonly RecordingEmailService _email = new();
    private readonly AvailabilityService _availability;
    private readonly AppointmentService _appointments;

    // Monday 2026-12-07 08:00 Asia/Manila (00:00 UTC)
    private static readonly DateOnly NextMonday = new(2026, 12, 14);

    public BookingWorkflowTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero));
        _clock = ClinicClock.Create(_fakeTime);
        var clinicOptions = Options.Create(new ClinicOptions
        {
            MinimumNoticeMinutes = 120,
            BookingWindowDays = 60,
            SlotIntervalMinutes = 15,
            PatientModifyCutoffHours = 24
        });
        _availability = new AvailabilityService(_db, _clock, options: clinicOptions);
        _appointments = new AppointmentService(
            _db,
            _availability,
            _email,
            _clock,
            NullLogger<AppointmentService>.Instance,
            clinicOptions);
    }

    [Fact]
    public void AppointmentStatus_PreservesLegacyIntegerValues_AndMapsScheduledToConfirmed()
    {
        Assert.Equal(0, (int)AppointmentStatus.Confirmed);
        Assert.Equal(1, (int)AppointmentStatus.Completed);
        Assert.Equal(2, (int)AppointmentStatus.Cancelled);
        Assert.Equal(3, (int)AppointmentStatus.Pending);
        Assert.Equal(4, (int)AppointmentStatus.NoShow);
    }

    [Fact]
    public void GenerateBookingReference_ProducesUniqueNonGuessableReferences()
    {
        var pattern = new Regex("^CB-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$");
        var references = Enumerable.Range(0, 100)
            .Select(_ => AppointmentService.GenerateBookingReference())
            .ToList();

        Assert.Equal(100, references.Distinct().Count());
        Assert.All(references, r => Assert.Matches(pattern, r));
    }

    [Fact]
    public async Task PatientBooking_StartsPending_HoldsSlot_RecordsHistory_AndSendsRequestEmail()
    {
        var req = new SlotBookingRequest(
            PatientId: 1,
            DoctorId: 1,
            ClinicServiceId: 1,
            StartTime: NextMonday.ToDateTime(new TimeOnly(9, 0)),
            Reason: "Annual wellness exam");

        var result = await _appointments.BookSlotAsync(req, isPatientActor: true, actor: "liam.carter@example.com (Patient)");

        Assert.True(result.Success);
        Assert.NotNull(result.AppointmentId);
        Assert.False(string.IsNullOrWhiteSpace(result.BookingReference));

        var saved = await _appointments.GetByIdAsync(result.AppointmentId!.Value);
        Assert.NotNull(saved);
        Assert.Equal(AppointmentStatus.Pending, saved.Status);
        Assert.Equal(result.BookingReference, saved.BookingReference);

        // Status history records who, what, when.
        var historyEntry = Assert.Single(saved.StatusHistory);
        Assert.Null(historyEntry.FromStatus);
        Assert.Equal(AppointmentStatus.Pending, historyEntry.ToStatus);
        Assert.Equal("Requested", historyEntry.Action);
        Assert.Equal("liam.carter@example.com (Patient)", historyEntry.ChangedBy);
        Assert.Equal(_clock.UtcNow, historyEntry.ChangedAtUtc);

        // Request email was sent with booking reference.
        var sentEmail = Assert.Single(_email.Sent);
        Assert.Contains("Appointment Request Received", sentEmail.Subject);
        Assert.Contains(result.BookingReference!, sentEmail.Subject);
        Assert.Contains(result.BookingReference!, sentEmail.Body);

        // Pending booking holds the slot against another patient.
        var secondPatient = await _appointments.BookSlotAsync(
            new SlotBookingRequest(2, 1, 1, NextMonday.ToDateTime(new TimeOnly(9, 0)), "Competing request"),
            isPatientActor: true);
        Assert.False(secondPatient.Success);
        Assert.True(secondPatient.IsConflict);
    }

    [Fact]
    public async Task StaffConfirmAndDecline_UpdateStatusRecordHistoryReleaseSlot_AndSendEmails()
    {
        var slot1 = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, NextMonday.ToDateTime(new TimeOnly(9, 0)), "Visit 1"),
            isPatientActor: true,
            actor: "liam.carter@example.com (Patient)");
        var slot2 = await _appointments.BookSlotAsync(
            new SlotBookingRequest(2, 1, 1, NextMonday.ToDateTime(new TimeOnly(10, 0)), "Visit 2"),
            isPatientActor: true,
            actor: "maya.brooks@example.com (Patient)");
        Assert.True(slot1.Success && slot2.Success);
        _email.Sent.Clear();

        // Confirm slot 1
        _fakeTime.Advance(TimeSpan.FromMinutes(30));
        var confirmRes = await _appointments.ConfirmAsync(slot1.AppointmentId!.Value, actor: "staff@clinic.example (Staff)");
        Assert.True(confirmRes.Success);

        var confirmed = await _appointments.GetByIdAsync(slot1.AppointmentId.Value);
        Assert.NotNull(confirmed);
        Assert.Equal(AppointmentStatus.Confirmed, confirmed.Status);
        Assert.Equal(2, confirmed.StatusHistory.Count);
        var confirmHistory = confirmed.StatusHistory.Last();
        Assert.Equal(AppointmentStatus.Pending, confirmHistory.FromStatus);
        Assert.Equal(AppointmentStatus.Confirmed, confirmHistory.ToStatus);
        Assert.Equal("Confirmed", confirmHistory.Action);
        Assert.Equal("staff@clinic.example (Staff)", confirmHistory.ChangedBy);

        var confirmEmail = Assert.Single(_email.Sent);
        Assert.Contains("Appointment Confirmed", confirmEmail.Subject);

        // Decline without a reason is rejected
        var missingReason = await _appointments.DeclineAsync(slot2.AppointmentId!.Value, "   ", actor: "staff@clinic.example (Staff)");
        Assert.False(missingReason.Success);
        Assert.Contains("reason", missingReason.Error, StringComparison.OrdinalIgnoreCase);

        // Decline with a reason transitions Pending -> Cancelled, records reason, sends decline email, and releases slot
        _email.Sent.Clear();
        _fakeTime.Advance(TimeSpan.FromMinutes(10));
        var declineRes = await _appointments.DeclineAsync(
            slot2.AppointmentId.Value,
            "Doctor attending an urgent procedure",
            actor: "staff@clinic.example (Staff)");
        Assert.True(declineRes.Success);

        var declined = await _appointments.GetByIdAsync(slot2.AppointmentId.Value);
        Assert.NotNull(declined);
        Assert.Equal(AppointmentStatus.Cancelled, declined.Status);
        var declineHistory = declined.StatusHistory.Last();
        Assert.Equal(AppointmentStatus.Pending, declineHistory.FromStatus);
        Assert.Equal(AppointmentStatus.Cancelled, declineHistory.ToStatus);
        Assert.Equal("Declined", declineHistory.Action);
        Assert.Equal("Doctor attending an urgent procedure", declineHistory.Notes);
        Assert.Equal("staff@clinic.example (Staff)", declineHistory.ChangedBy);

        var declineEmail = Assert.Single(_email.Sent);
        Assert.Contains("Appointment Request Declined", declineEmail.Subject);
        Assert.Contains("Doctor attending an urgent procedure", declineEmail.Body);

        // Released slot can now be booked by another patient
        var rebooked = await _appointments.BookSlotAsync(
            new SlotBookingRequest(3, 1, 1, NextMonday.ToDateTime(new TimeOnly(10, 0)), "New request"),
            isPatientActor: true);
        Assert.True(rebooked.Success);
    }

    [Fact]
    public async Task PatientCancelAndReschedule_Enforces24HourCutoff_ReturnsRescheduleToPending_AndSendsEmails()
    {
        // Confirm an appointment for Monday 2026-12-14 10:00 Manila
        var booked = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, NextMonday.ToDateTime(new TimeOnly(10, 0)), "Checkup"),
            isPatientActor: true,
            actor: "liam.carter@example.com (Patient)");
        Assert.True(booked.Success);
        Assert.True((await _appointments.ConfirmAsync(booked.AppointmentId!.Value, actor: "staff@clinic.example (Staff)")).Success);

        // Set clock to Sunday 2026-12-13 10:01 Manila (02:01 UTC) -> 23h 59m before appointment (< 24h cutoff)
        _fakeTime.SetUtcNow(new DateTimeOffset(2026, 12, 13, 2, 1, 0, TimeSpan.Zero));

        var loadedInsideCutoff = await _appointments.GetByIdAsync(booked.AppointmentId.Value);
        Assert.False(_appointments.CanModify(loadedInsideCutoff!, isStaffOrAdmin: false));
        Assert.True(_appointments.CanModify(loadedInsideCutoff!, isStaffOrAdmin: true));

        var cancelBlocked = await _appointments.CancelAsync(booked.AppointmentId.Value, isPatientActor: true);
        Assert.False(cancelBlocked.Success);
        Assert.Contains("24 hours", cancelBlocked.Error);

        var reschedBlocked = await _appointments.RescheduleSlotAsync(
            booked.AppointmentId.Value,
            NextMonday.AddDays(1).ToDateTime(new TimeOnly(11, 0)),
            isPatientActor: true);
        Assert.False(reschedBlocked.Success);
        Assert.Contains("24 hours", reschedBlocked.Error);

        // Set clock to Sunday 2026-12-13 10:00 Manila (02:00 UTC) -> exactly 24h before appointment -> ALLOWED!
        _fakeTime.SetUtcNow(new DateTimeOffset(2026, 12, 13, 2, 0, 0, TimeSpan.Zero));
        Assert.True(_appointments.CanModify(loadedInsideCutoff!, isStaffOrAdmin: false));

        _email.Sent.Clear();
        var reschedOk = await _appointments.RescheduleSlotAsync(
            booked.AppointmentId.Value,
            NextMonday.AddDays(1).ToDateTime(new TimeOnly(11, 0)),
            isPatientActor: true,
            actor: "liam.carter@example.com (Patient)");
        Assert.True(reschedOk.Success);

        // Patient reschedule returns status from Confirmed -> Pending!
        var rescheduled = await _appointments.GetByIdAsync(booked.AppointmentId.Value);
        Assert.NotNull(rescheduled);
        Assert.Equal(AppointmentStatus.Pending, rescheduled.Status);
        var reschedHistory = rescheduled.StatusHistory.Last();
        Assert.Equal(AppointmentStatus.Confirmed, reschedHistory.FromStatus);
        Assert.Equal(AppointmentStatus.Pending, reschedHistory.ToStatus);
        Assert.Equal("Rescheduled", reschedHistory.Action);

        var reschedEmail = Assert.Single(_email.Sent);
        Assert.Contains("Appointment Rescheduled", reschedEmail.Subject);
        Assert.Contains("pending clinic confirmation", reschedEmail.Body, StringComparison.OrdinalIgnoreCase);

        // Patient cancel (>= 24h before new time 2026-12-15 11:00) succeeds and sends cancellation email
        _email.Sent.Clear();
        var cancelOk = await _appointments.CancelAsync(
            booked.AppointmentId.Value,
            isPatientActor: true,
            actor: "liam.carter@example.com (Patient)");
        Assert.True(cancelOk.Success);

        var cancelled = await _appointments.GetByIdAsync(booked.AppointmentId.Value);
        Assert.Equal(AppointmentStatus.Cancelled, cancelled!.Status);
        Assert.Equal("Cancelled", cancelled.StatusHistory.Last().Action);

        var cancelEmail = Assert.Single(_email.Sent);
        Assert.Contains("Appointment Cancelled", cancelEmail.Subject);
    }

    [Fact]
    public async Task StaffCompleteAndMarkNoShow_EnforceCheckInAndGraceRules_AndRecordHistory()
    {
        var pendingReq = await _appointments.BookSlotAsync(
            new SlotBookingRequest(1, 1, 1, NextMonday.ToDateTime(new TimeOnly(9, 0)), "Visit A"),
            isPatientActor: true);
        var pendingReq2 = await _appointments.BookSlotAsync(
            new SlotBookingRequest(2, 1, 1, NextMonday.ToDateTime(new TimeOnly(10, 0)), "Visit B"),
            isPatientActor: true);

        // Pending appointments cannot be marked Completed or NoShow until confirmed.
        var completePending = await _appointments.CompleteAsync(pendingReq.AppointmentId!.Value);
        Assert.False(completePending.Success);
        var noShowPending = await _appointments.MarkNoShowAsync(pendingReq.AppointmentId.Value);
        Assert.False(noShowPending.Success);

        // Confirm both.
        Assert.True((await _appointments.ConfirmAsync(pendingReq.AppointmentId.Value)).Success);
        Assert.True((await _appointments.ConfirmAsync(pendingReq2.AppointmentId!.Value)).Success);

        // Advance to appointment day after the 15-minute No-Show grace period for both visits (10:20 Manila = 02:20 UTC).
        _fakeTime.SetUtcNow(new DateTimeOffset(2026, 12, 14, 2, 20, 0, TimeSpan.Zero));

        // Confirmed -> Arrived -> InConsultation -> Completed.
        Assert.True((await _appointments.CheckInAsync(pendingReq.AppointmentId.Value, actor: "staff@clinic.example (Staff)")).Success);
        Assert.True((await _appointments.StartConsultationAsync(pendingReq.AppointmentId.Value, actor: "staff@clinic.example (Staff)")).Success);
        Assert.True((await _appointments.CompleteAsync(pendingReq.AppointmentId.Value, actor: "admin@clinic.example (Admin)")).Success);

        // Confirmed -> NoShow after start + 15 min grace.
        Assert.True((await _appointments.MarkNoShowAsync(pendingReq2.AppointmentId.Value, actor: "staff@clinic.example (Staff)")).Success);

        var completedAppt = await _appointments.GetByIdAsync(pendingReq.AppointmentId.Value);
        Assert.Equal(AppointmentStatus.Completed, completedAppt!.Status);
        Assert.Equal("Completed", completedAppt.StatusHistory.Last().Action);
        Assert.Equal("admin@clinic.example (Admin)", completedAppt.StatusHistory.Last().ChangedBy);

        var noShowAppt = await _appointments.GetByIdAsync(pendingReq2.AppointmentId.Value);
        Assert.Equal(AppointmentStatus.NoShow, noShowAppt!.Status);
        Assert.Equal("No-Show", noShowAppt.StatusHistory.Last().Action);
        Assert.Equal("staff@clinic.example (Staff)", noShowAppt.StatusHistory.Last().ChangedBy);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class RecordingEmailService : IEmailService
    {
        public List<(string ToEmail, string ToName, string Subject, string Body)> Sent { get; } = [];

        public Task SendAsync(string toEmail, string toName, string subject, string body, CancellationToken cancellationToken = default)
        {
            Sent.Add((toEmail, toName, subject, body));
            return Task.CompletedTask;
        }
    }
}
