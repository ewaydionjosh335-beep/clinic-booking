using System.Data;
using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Services;

public record CreateGroupSessionRequest(
    int DoctorId,
    int ClinicServiceId,
    DateTime StartTime,
    int Capacity);

public record GroupSessionResult(
    bool Success,
    string? Error = null,
    int? SessionId = null);

public record GroupSessionCancelResult(
    bool Success,
    string? Error = null,
    int CancelledSeatCount = 0);

public record GroupSessionSummary(
    int Id,
    int DoctorId,
    string DoctorName,
    string DoctorSpecialization,
    int ClinicServiceId,
    string ServiceName,
    int DurationMinutes,
    DateTime StartTime,
    DateTime EndTime,
    int Capacity,
    int BookedCount,
    bool IsCancelled,
    string? CancellationReason,
    bool AllowPatientSelfBooking,
    ServiceApprovalMode ApprovalMode,
    ServiceAudience Audience)
{
    public int RemainingSeats => Math.Max(0, Capacity - BookedCount);
    public bool IsFull => BookedCount >= Capacity;
    public string SeatCountLabel => $"{BookedCount} of {Capacity}";
}

public record GroupSessionDetails(
    GroupSessionSummary Summary,
    IReadOnlyList<Appointment> Seats);

public class GroupSessionService(
    AppDbContext db,
    AvailabilityService availability,
    IEmailService emailService,
    ClinicClock clock,
    ILogger<GroupSessionService> logger,
    NotificationService? notificationService = null,
    ServiceBookingRuleService? bookingRuleService = null)
{
    public const int MinCapacity = 2;
    public const int MaxCapacity = 100;

    private readonly NotificationService _notificationService =
        notificationService ?? new NotificationService(
            emailService,
            NullLogger<NotificationService>.Instance,
            new NotificationPreferenceService(db, clock));
    private readonly ServiceBookingRuleService _bookingRuleService =
        bookingRuleService ?? new ServiceBookingRuleService(db, clock);

    public async Task<List<GroupSessionSummary>> GetSessionsAsync(
        bool includePast = false,
        bool includeCancelled = false,
        int? doctorId = null,
        int? clinicServiceId = null)
    {
        var now = clock.Now;
        var query = db.GroupSessions
            .AsNoTracking()
            .Include(g => g.Doctor)
            .Include(g => g.ClinicService)
            .Include(g => g.Appointments)
            .AsQueryable();

        if (!includePast)
        {
            query = query.Where(g => g.EndTime > now);
        }

        if (!includeCancelled)
        {
            query = query.Where(g => !g.IsCancelled);
        }

        if (doctorId.HasValue && doctorId.Value > 0)
        {
            query = query.Where(g => g.DoctorId == doctorId.Value);
        }

        if (clinicServiceId.HasValue && clinicServiceId.Value > 0)
        {
            query = query.Where(g => g.ClinicServiceId == clinicServiceId.Value);
        }

        var sessions = await query
            .OrderBy(g => g.StartTime)
            .ThenBy(g => g.Id)
            .ToListAsync();

        return sessions.Select(ToSummary).ToList();
    }

    public async Task<GroupSessionDetails?> GetSessionDetailsAsync(int sessionId)
    {
        var session = await db.GroupSessions
            .AsNoTracking()
            .Include(g => g.Doctor)
            .Include(g => g.ClinicService)
            .Include(g => g.Appointments.OrderBy(a => a.CreatedAt))
                .ThenInclude(a => a.Patient)
                    .ThenInclude(p => p!.GuardianUser)
            .FirstOrDefaultAsync(g => g.Id == sessionId);

        if (session is null)
        {
            return null;
        }

        return new GroupSessionDetails(ToSummary(session), session.Appointments.ToList());
    }

    public async Task<GroupSessionResult> CreateSessionAsync(
        CreateGroupSessionRequest request,
        DateTime? now = null)
    {
        if (request.Capacity < MinCapacity || request.Capacity > MaxCapacity)
        {
            return new GroupSessionResult(false, $"Capacity must be between {MinCapacity} and {MaxCapacity} seats.");
        }

        var referenceNow = now ?? clock.Now;

        return await ExecuteInWriteTransactionAsync(async () =>
        {
            var service = await db.ClinicServices
                .AsNoTracking()
                .Include(s => s.ServiceDoctors)
                .FirstOrDefaultAsync(s => s.Id == request.ClinicServiceId);
            if (service is null || !service.IsActive)
            {
                return new GroupSessionResult(false, "Selected group service is not active.");
            }

            if (!service.IsGroupService)
            {
                return new GroupSessionResult(false, $"{service.Name} is not configured as a group service.");
            }

            var doctor = await db.Doctors
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == request.DoctorId);
            if (doctor is null || !doctor.IsActive)
            {
                return new GroupSessionResult(false, "Selected doctor is not active.");
            }

            if (service.ServiceDoctors.Count > 0 &&
                !service.ServiceDoctors.Any(sd => sd.DoctorId == request.DoctorId))
            {
                return new GroupSessionResult(false, $"{doctor.FullName} does not offer {service.Name}.");
            }

            var startTime = request.StartTime;
            var endTime = startTime.AddMinutes(service.DurationMinutes);

            var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
                startTime, endTime, requireFuture: true, now: referenceNow);
            if (timeErrors.Count > 0)
            {
                return new GroupSessionResult(false, string.Join(" ", timeErrors));
            }

            var scheduleError = await availability.ValidateDoctorScheduleAsync(
                request.DoctorId, startTime, endTime);
            if (scheduleError is not null)
            {
                return new GroupSessionResult(false, scheduleError);
            }

            var overlappingAppt = await db.Appointments
                .AsNoTracking()
                .Where(a =>
                    a.DoctorId == request.DoctorId &&
                    a.Status != AppointmentStatus.Cancelled &&
                    startTime < a.EndTime &&
                    endTime > a.StartTime)
                .OrderBy(a => a.StartTime)
                .FirstOrDefaultAsync();
            if (overlappingAppt is not null)
            {
                return new GroupSessionResult(
                    false,
                    $"{doctor.FullName} already has an appointment from {overlappingAppt.StartTime:yyyy-MM-dd HH:mm} to {overlappingAppt.EndTime:HH:mm}.");
            }

            var overlappingSession = await db.GroupSessions
                .AsNoTracking()
                .Where(g =>
                    !g.IsCancelled &&
                    g.DoctorId == request.DoctorId &&
                    startTime < g.EndTime &&
                    endTime > g.StartTime)
                .OrderBy(g => g.StartTime)
                .FirstOrDefaultAsync();
            if (overlappingSession is not null)
            {
                return new GroupSessionResult(
                    false,
                    $"{doctor.FullName} already has a group session from {overlappingSession.StartTime:yyyy-MM-dd HH:mm} to {overlappingSession.EndTime:HH:mm}.");
            }

            var session = new GroupSession
            {
                DoctorId = doctor.Id,
                ClinicServiceId = service.Id,
                StartTime = startTime,
                EndTime = endTime,
                Capacity = request.Capacity,
                IsCancelled = false,
                CreatedAtUtc = clock.UtcNow
            };

            db.GroupSessions.Add(session);
            await db.SaveChangesAsync();
            return new GroupSessionResult(true, SessionId: session.Id);
        });
    }

    public async Task<AppointmentResult> BookSeatAsync(
        int sessionId,
        int patientId,
        string reason,
        bool isPatientActor = true,
        DateTime? now = null,
        string? actor = null,
        string? ruleOverrideReason = null,
        int? patientPackageId = null)
    {
        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            return new AppointmentResult(false, "Please provide a reason for attending this session.");
        }

        if (trimmedReason.Length > 500)
        {
            return new AppointmentResult(false, "Reason cannot exceed 500 characters.");
        }

        var referenceNow = now ?? clock.Now;
        var actorLabel = string.IsNullOrWhiteSpace(actor)
            ? (isPatientActor ? Roles.Patient : Roles.Staff)
            : actor.Trim();
        var createdId = 0;
        var bookingRef = string.Empty;
        var resultingStatus = isPatientActor ? AppointmentStatus.Pending : AppointmentStatus.Confirmed;

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var session = await db.GroupSessions
                .AsNoTracking()
                .Include(g => g.Doctor)
                .Include(g => g.ClinicService)
                    .ThenInclude(s => s!.ServiceDoctors)
                .FirstOrDefaultAsync(g => g.Id == sessionId);

            if (session is null)
            {
                return new AppointmentResult(false, "Group session not found.");
            }

            if (session.IsCancelled)
            {
                return new AppointmentResult(false, "This group session has been cancelled.");
            }

            if (session.StartTime <= referenceNow)
            {
                return new AppointmentResult(false, "This group session has already started or ended.");
            }

            if (session.Doctor is null || !session.Doctor.IsActive)
            {
                return new AppointmentResult(false, "The doctor for this group session is no longer active.");
            }

            if (session.ClinicService is null || !session.ClinicService.IsActive || !session.ClinicService.IsGroupService)
            {
                return new AppointmentResult(false, "This group service is no longer available for booking.");
            }

            var patientExists = await db.Patients.AsNoTracking().AnyAsync(p => p.Id == patientId);
            if (!patientExists)
            {
                return new AppointmentResult(false, "Selected patient was not found.");
            }

            // Enforce one seat per patient per session inside the write transaction.
            var alreadyBooked = await db.Appointments
                .AnyAsync(a =>
                    a.GroupSessionId == session.Id &&
                    a.PatientId == patientId &&
                    a.Status != AppointmentStatus.Cancelled);
            if (alreadyBooked)
            {
                var msg = isPatientActor
                    ? "This patient already has a seat reserved in this group session."
                    : "This patient already has a seat in this group session.";
                return new AppointmentResult(false, msg, IsConflict: true);
            }

            // Enforce capacity inside the write transaction (serialized via BEGIN IMMEDIATE on SQLite).
            var bookedCount = await db.Appointments
                .CountAsync(a =>
                    a.GroupSessionId == session.Id &&
                    a.Status != AppointmentStatus.Cancelled);
            if (bookedCount >= session.Capacity)
            {
                return new AppointmentResult(
                    false,
                    "This group session is full. You can join the waitlist to be notified if a seat opens.",
                    IsConflict: true);
            }

            // Enforce per-service booking rules (audience, self-booking, doctor, notice/advance, active limit).
            var ruleEval = await _bookingRuleService.EvaluateAsync(
                session.ClinicService,
                session.DoctorId,
                patientId,
                isPatientActor,
                startTime: session.StartTime,
                globalMinimumNoticeMinutes: availability.MinimumNoticeMinutes,
                globalBookingWindowDays: availability.BookingWindowDays,
                now: referenceNow,
                staffOverrideReason: isPatientActor ? null : ruleOverrideReason);
            if (!ruleEval.IsAllowed)
            {
                return new AppointmentResult(false, ruleEval.Error);
            }

            // Enforce patient overlap and doctor overlap against anything OUTSIDE this group session.
            var conflict = await availability.FindConflictAsync(
                session.DoctorId,
                patientId,
                session.StartTime,
                session.EndTime,
                hidePatientDetails: isPatientActor,
                allowGroupSessionId: session.Id);
            if (conflict is not null)
            {
                return new AppointmentResult(false, conflict, IsConflict: true);
            }

            PatientPackage? reservedPackage = null;
            if (patientPackageId.HasValue)
            {
                var pkgRes = await PackageService.ReserveSessionInTransactionAsync(
                    db,
                    patientPackageId.Value,
                    patientId,
                    session.ClinicServiceId,
                    DateOnly.FromDateTime(referenceNow));
                if (!pkgRes.Success)
                {
                    return new AppointmentResult(false, pkgRes.Error, IsConflict: true);
                }

                reservedPackage = pkgRes.Package;
            }

            var isAutoConfirmed = isPatientActor && session.ClinicService.ApprovalMode == ServiceApprovalMode.AutoConfirm;
            resultingStatus = !isPatientActor || isAutoConfirmed
                ? AppointmentStatus.Confirmed
                : AppointmentStatus.Pending;

            var historyAction = !isPatientActor
                ? "Group Seat Booked"
                : isAutoConfirmed
                    ? "Auto-Confirmed"
                    : "Requested";

            var historyNotes = !isPatientActor
                ? $"Booked seat in group session #{session.Id} by clinic staff."
                : isAutoConfirmed
                    ? $"Automatically confirmed seat in group session #{session.Id}."
                    : $"Requested seat in group session #{session.Id}; awaiting clinic confirmation.";

            if (!isPatientActor && ruleEval.OverriddenRules is { Count: > 0 } && !string.IsNullOrWhiteSpace(ruleOverrideReason))
            {
                historyNotes = $"{historyNotes} Rule override ({string.Join(", ", ruleEval.OverriddenRules)}): {ruleOverrideReason.Trim()}";
            }

            if (reservedPackage is not null)
            {
                historyNotes = $"{historyNotes} 1 session reserved from package \"{reservedPackage.PackageName}\".";
            }

            bookingRef = await GenerateUniqueBookingReferenceAsync();
            var nowUtc = clock.UtcNow;

            var appointment = new Appointment
            {
                BookingReference = bookingRef,
                PatientId = patientId,
                DoctorId = session.DoctorId,
                ClinicServiceId = session.ClinicServiceId,
                GroupSessionId = session.Id,
                PatientPackageId = reservedPackage?.Id,
                PackageSessionState = reservedPackage is not null ? PackageSessionState.Reserved : PackageSessionState.None,
                StartTime = session.StartTime,
                EndTime = session.EndTime,
                Reason = trimmedReason,
                Status = resultingStatus,
                IsOnline = session.ClinicService.Mode == ServiceMode.Online,
                CreatedAt = nowUtc
            };

            appointment.StatusHistory.Add(new AppointmentStatusHistory
            {
                FromStatus = null,
                ToStatus = resultingStatus,
                Action = historyAction,
                ChangedBy = actorLabel,
                Notes = historyNotes,
                ChangedAtUtc = nowUtc
            });

            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            createdId = appointment.Id;

            return new AppointmentResult(
                true,
                AppointmentId: createdId,
                BookingReference: bookingRef,
                ResultingStatus: resultingStatus);
        });

        if (!result.Success)
        {
            return result;
        }

        var eventType = resultingStatus == AppointmentStatus.Confirmed
            ? NotificationEventType.AppointmentConfirmed
            : NotificationEventType.AppointmentRequested;
        var warning = await TrySendSeatBookedNotificationAsync(createdId, eventType);
        return result with { Warning = warning };
    }

    public async Task<GroupSessionCancelResult> CancelSessionAsync(
        int sessionId,
        string reason,
        string? actor = null)
    {
        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            return new GroupSessionCancelResult(false, "Please provide a reason for cancelling this group session.");
        }

        if (trimmedReason.Length > 500)
        {
            return new GroupSessionCancelResult(false, "Cancellation reason cannot exceed 500 characters.");
        }

        var actorLabel = string.IsNullOrWhiteSpace(actor) ? Roles.Staff : actor.Trim();
        var notificationsToSend = new List<(string? UserId, string Email, string PatientName, string BookingReference)>();
        var doctorLabel = string.Empty;
        var serviceLabel = string.Empty;
        DateTime sessionStart = default;
        DateTime sessionEnd = default;

        var txResult = await ExecuteInWriteTransactionAsync(async () =>
        {
            var session = await db.GroupSessions
                .Include(g => g.Doctor)
                .Include(g => g.ClinicService)
                .Include(g => g.Appointments)
                    .ThenInclude(a => a.Patient)
                        .ThenInclude(p => p!.User)
                .Include(g => g.Appointments)
                    .ThenInclude(a => a.Patient)
                        .ThenInclude(p => p!.GuardianUser)
                .FirstOrDefaultAsync(g => g.Id == sessionId);

            if (session is null)
            {
                return new GroupSessionCancelResult(false, "Group session not found.");
            }

            if (session.IsCancelled)
            {
                return new GroupSessionCancelResult(false, "This group session is already cancelled.");
            }

            var utcNow = clock.UtcNow;
            session.IsCancelled = true;
            session.CancellationReason = trimmedReason;
            session.CancelledAtUtc = utcNow;

            doctorLabel = session.Doctor is null
                ? $"Doctor #{session.DoctorId}"
                : $"{session.Doctor.FullName} ({session.Doctor.Specialization})";
            serviceLabel = session.ClinicService?.Name ?? "Group Session";
            sessionStart = session.StartTime;
            sessionEnd = session.EndTime;

            var cancellableSeats = session.Appointments
                .Where(a =>
                    a.Status != AppointmentStatus.Cancelled &&
                    a.Status != AppointmentStatus.Completed &&
                    a.Status != AppointmentStatus.NoShow)
                .ToList();

            foreach (var seat in cancellableSeats)
            {
                var previous = seat.Status;
                seat.Status = AppointmentStatus.Cancelled;
                var released = await PackageService.ReleaseReservedSessionAsync(db, seat);
                db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
                {
                    AppointmentId = seat.Id,
                    FromStatus = previous,
                    ToStatus = AppointmentStatus.Cancelled,
                    Action = "Group Session Cancelled",
                    ChangedBy = actorLabel,
                    Notes = released
                        ? $"Group session cancelled: {trimmedReason} Reserved package session released."
                        : $"Group session cancelled: {trimmedReason}",
                    ChangedAtUtc = utcNow
                });

                if (seat.Patient is not null)
                {
                    notificationsToSend.Add((
                        PatientService.ResolveNotificationUserId(seat.Patient),
                        PatientService.ResolveNotificationEmail(seat.Patient),
                        $"{seat.Patient.FirstName} {seat.Patient.LastName}",
                        seat.BookingReference));
                }
            }

            await db.SaveChangesAsync();
            return new GroupSessionCancelResult(true, CancelledSeatCount: cancellableSeats.Count);
        });

        if (!txResult.Success)
        {
            return txResult;
        }

        // Notify every cancelled attendee via the shared NotificationService; failures never block cancellation.
        foreach (var recipient in notificationsToSend)
        {
            var refSuffix = string.IsNullOrWhiteSpace(recipient.BookingReference)
                ? string.Empty
                : $" ({recipient.BookingReference})";
            var subject = $"ClinicBooking: Group Session Cancelled{refSuffix}";
            var body = $"""
                Hello {recipient.PatientName},

                The group session you were booked for has been cancelled by the clinic.

                Patient: {recipient.PatientName}
                Reference: {recipient.BookingReference}
                Service: {serviceLabel}
                Doctor: {doctorLabel}
                Scheduled Time: {sessionStart:yyyy-MM-dd HH:mm} - {sessionEnd:HH:mm} ({clock.TimeZoneId})
                Reason: {trimmedReason}

                Please sign in to ClinicBooking to view other upcoming sessions.

                Thank you,
                ClinicBooking
                """;

            await _notificationService.SendEmailAsync(
                NotificationEventType.GroupSessionCancelled,
                recipient.UserId,
                recipient.Email,
                recipient.PatientName,
                subject,
                body);
        }

        return txResult;
    }

    private async Task<string?> TrySendSeatBookedNotificationAsync(int appointmentId, NotificationEventType eventType)
    {
        var appt = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
                .ThenInclude(p => p!.User)
            .Include(a => a.Patient)
                .ThenInclude(p => p!.GuardianUser)
            .Include(a => a.Doctor)
            .Include(a => a.ClinicService)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appt?.Patient is null || appt.Doctor is null)
        {
            return null;
        }

        var patientName = $"{appt.Patient.FirstName} {appt.Patient.LastName}";
        var recipientEmail = PatientService.ResolveNotificationEmail(appt.Patient);
        var recipientUserId = PatientService.ResolveNotificationUserId(appt.Patient);
        var refSuffix = string.IsNullOrWhiteSpace(appt.BookingReference)
            ? string.Empty
            : $" ({appt.BookingReference})";
        var isConfirmed = eventType == NotificationEventType.AppointmentConfirmed;

        var subject = isConfirmed
            ? $"ClinicBooking: Group Session Seat Confirmed{refSuffix}"
            : $"ClinicBooking: Group Session Request Received{refSuffix}";
        var intro = isConfirmed
            ? "Your seat in the clinic group session has been confirmed."
            : "We have received your request for a seat in the clinic group session. It is awaiting clinic confirmation.";
        var serviceName = appt.ClinicService?.Name ?? "Group Session";
        var telehealthLine = appt.IsOnline
            ? !string.IsNullOrWhiteSpace(appt.MeetingLink)
                ? $"Visit Mode: Online\nMeeting Link: {appt.MeetingLink}\n"
                : $"Visit Mode: Online\nMeeting Link: {TelehealthService.MissingLinkMessage}.\n"
            : string.Empty;

        var body = $"""
            Hello {patientName},

            {intro}

            Patient: {patientName}
            Reference: {appt.BookingReference}
            Group Service: {serviceName}
            Doctor: {appt.Doctor.FullName} ({appt.Doctor.Specialization})
            {telehealthLine}Date & Time: {appt.StartTime:yyyy-MM-dd HH:mm} - {appt.EndTime:HH:mm} ({clock.TimeZoneId})
            Reason: {appt.Reason}
            Status: {appt.Status.ToDisplayName()}

            Thank you,
            ClinicBooking
            """;

        var sendResult = await _notificationService.SendEmailAsync(
            eventType,
            recipientUserId,
            recipientEmail,
            patientName,
            subject,
            body);

        if (!sendResult.Sent && !sendResult.SkippedByPreference)
        {
            logger.LogWarning("Group seat notification failed for appointment {AppointmentId}", appointmentId);
            return "Seat saved, but the confirmation email notification could not be sent.";
        }

        return null;
    }

    private async Task<string> GenerateUniqueBookingReferenceAsync()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var candidate = AppointmentService.GenerateBookingReference();
            var exists = await db.Appointments
                .AsNoTracking()
                .AnyAsync(a => a.BookingReference == candidate);
            if (!exists)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Failed to generate a unique booking reference.");
    }

    private static GroupSessionSummary ToSummary(GroupSession session)
    {
        var bookedCount = session.Appointments.Count(a => a.Status != AppointmentStatus.Cancelled);
        return new GroupSessionSummary(
            Id: session.Id,
            DoctorId: session.DoctorId,
            DoctorName: session.Doctor?.FullName ?? $"Doctor #{session.DoctorId}",
            DoctorSpecialization: session.Doctor?.Specialization ?? string.Empty,
            ClinicServiceId: session.ClinicServiceId,
            ServiceName: session.ClinicService?.Name ?? "Group Session",
            DurationMinutes: session.ClinicService?.DurationMinutes ?? (int)Math.Round((session.EndTime - session.StartTime).TotalMinutes),
            StartTime: session.StartTime,
            EndTime: session.EndTime,
            Capacity: session.Capacity,
            BookedCount: bookedCount,
            IsCancelled: session.IsCancelled,
            CancellationReason: session.CancellationReason,
            AllowPatientSelfBooking: session.ClinicService?.AllowPatientSelfBooking ?? true,
            ApprovalMode: session.ClinicService?.ApprovalMode ?? ServiceApprovalMode.StaffApproval,
            Audience: session.ClinicService?.Audience ?? ServiceAudience.Anyone);
    }

    private async Task<TResult> ExecuteInWriteTransactionAsync<TResult>(Func<Task<TResult>> action)
        where TResult : class
    {
        static bool IsSuccess(TResult result) => result switch
        {
            AppointmentResult ar => ar.Success,
            GroupSessionResult gr => gr.Success,
            GroupSessionCancelResult cr => cr.Success,
            _ => true
        };

        if (db.Database.IsSqlite())
        {
            await db.Database.OpenConnectionAsync();
            var conn = (SqliteConnection)db.Database.GetDbConnection();
            await using var sqliteTx = conn.BeginTransaction(IsolationLevel.Serializable, deferred: false);
            await db.Database.UseTransactionAsync(sqliteTx);
            try
            {
                var result = await action();
                if (IsSuccess(result))
                {
                    await sqliteTx.CommitAsync();
                }
                else
                {
                    await sqliteTx.RollbackAsync();
                }

                return result;
            }
            catch
            {
                await sqliteTx.RollbackAsync();
                throw;
            }
            finally
            {
                await db.Database.UseTransactionAsync(null);
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var txResult = await action();
        if (IsSuccess(txResult))
        {
            await tx.CommitAsync();
        }
        else
        {
            await tx.RollbackAsync();
        }

        return txResult;
    }
}
