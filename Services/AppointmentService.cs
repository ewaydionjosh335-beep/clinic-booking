using System.Data;
using System.Security.Cryptography;
using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Services;

public record AppointmentResult(
    bool Success,
    string? Error = null,
    bool IsConflict = false,
    string? Warning = null,
    int? AppointmentId = null,
    string? BookingReference = null,
    AppointmentStatus? ResultingStatus = null);

public record SlotBookingRequest(
    int PatientId,
    int DoctorId,
    int ClinicServiceId,
    DateTime StartTime,
    string Reason,
    int? PatientPackageId = null);

public class AppointmentService(
    AppDbContext db,
    AvailabilityService availability,
    IEmailService emailService,
    ClinicClock clock,
    ILogger<AppointmentService> logger,
    IOptions<ClinicOptions>? options = null,
    WaitlistService? waitlistService = null,
    NotificationService? notificationService = null,
    ServiceBookingRuleService? bookingRuleService = null)
{
    private const string ReferenceAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private readonly ClinicOptions _options = options?.Value ?? new ClinicOptions();
    private readonly NotificationService _notificationService =
        notificationService ?? new NotificationService(
            emailService,
            NullLogger<NotificationService>.Instance,
            new NotificationPreferenceService(db, clock));
    private readonly ServiceBookingRuleService _bookingRuleService =
        bookingRuleService ?? new ServiceBookingRuleService(db, clock);

    public int PatientModifyCutoffHours => Math.Max(0, _options.PatientModifyCutoffHours);
    public int NoShowGracePeriodMinutes => Math.Max(0, _options.NoShowGracePeriodMinutes);

    public bool CanCheckIn(Appointment appointment, DateOnly? today = null) =>
        !appointment.IsOnline &&
        appointment.Status == AppointmentStatus.Confirmed &&
        DateOnly.FromDateTime(appointment.StartTime) == (today ?? clock.Today);

    public bool CanStartConsultation(Appointment appointment) =>
        appointment.IsOnline
            ? appointment.Status == AppointmentStatus.Confirmed
            : appointment.Status == AppointmentStatus.Arrived;

    public bool CanComplete(Appointment appointment) =>
        appointment.Status == AppointmentStatus.InConsultation;

    public bool CanMarkNoShow(Appointment appointment, DateTime? now = null) =>
        appointment.Status == AppointmentStatus.Confirmed &&
        (now ?? clock.Now) >= appointment.StartTime.AddMinutes(NoShowGracePeriodMinutes);

    public static string GenerateBookingReference()
    {
        Span<char> chars = stackalloc char[12];
        chars[0] = 'C';
        chars[1] = 'B';
        chars[2] = '-';
        for (var i = 3; i < 7; i++)
        {
            chars[i] = ReferenceAlphabet[RandomNumberGenerator.GetInt32(ReferenceAlphabet.Length)];
        }
        chars[7] = '-';
        for (var i = 8; i < 12; i++)
        {
            chars[i] = ReferenceAlphabet[RandomNumberGenerator.GetInt32(ReferenceAlphabet.Length)];
        }

        return new string(chars);
    }

    public bool CanModify(Appointment appointment, bool isStaffOrAdmin)
    {
        if (!appointment.Status.IsActive())
        {
            return false;
        }

        if (isStaffOrAdmin)
        {
            return true;
        }

        return appointment.StartTime >= clock.Now.AddHours(PatientModifyCutoffHours);
    }

    public async Task<List<Appointment>> GetAllAsync(
        DateOnly? date = null,
        int? doctorId = null,
        AppointmentStatus? status = null,
        int? patientId = null,
        string? reference = null,
        IReadOnlyCollection<int>? patientIds = null)
    {
        var query = db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
                .ThenInclude(p => p!.GuardianUser)
            .Include(a => a.Doctor)
            .Include(a => a.ClinicService)
            .AsQueryable();

        if (date.HasValue)
        {
            var dayStart = date.Value.ToDateTime(TimeOnly.MinValue);
            var dayEnd = dayStart.AddDays(1);
            query = query.Where(a => a.StartTime >= dayStart && a.StartTime < dayEnd);
        }

        if (doctorId.HasValue)
        {
            query = query.Where(a => a.DoctorId == doctorId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(a => a.Status == status.Value);
        }

        if (patientId.HasValue)
        {
            query = query.Where(a => a.PatientId == patientId.Value);
        }

        if (patientIds is not null)
        {
            if (patientIds.Count == 0)
            {
                return [];
            }

            query = query.Where(a => patientIds.Contains(a.PatientId));
        }

        if (!string.IsNullOrWhiteSpace(reference))
        {
            var trimmedRef = reference.Trim().ToUpperInvariant();
            query = query.Where(a => a.BookingReference.ToUpper().Contains(trimmedRef));
        }

        return await query
            .OrderBy(a => a.StartTime)
            .ToListAsync();
    }

    public Task<List<Appointment>> GetPendingAsync() =>
        db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
            .Include(a => a.ClinicService)
            .Where(a => a.Status == AppointmentStatus.Pending)
            .OrderBy(a => a.StartTime)
            .ToListAsync();

    public Task<Appointment?> GetByIdAsync(int id) =>
        db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
                .ThenInclude(p => p!.User)
            .Include(a => a.Patient)
                .ThenInclude(p => p!.GuardianUser)
            .Include(a => a.Doctor)
            .Include(a => a.ClinicService)
            .Include(a => a.PatientPackage)
            .Include(a => a.StatusHistory.OrderBy(h => h.ChangedAtUtc))
            .FirstOrDefaultAsync(a => a.Id == id);

    public async Task<AppointmentResult> BookSlotAsync(
        SlotBookingRequest request,
        bool isPatientActor = true,
        DateTime? now = null,
        string? actor = null,
        string? ruleOverrideReason = null)
    {
        var trimmedReason = request.Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            return new AppointmentResult(false, "Please provide a reason for the appointment.");
        }

        if (trimmedReason.Length > 500)
        {
            return new AppointmentResult(false, "Reason cannot exceed 500 characters.");
        }

        var referenceNow = now ?? clock.Now;
        var initialStatus = isPatientActor ? AppointmentStatus.Pending : AppointmentStatus.Confirmed;
        var actorLabel = NormalizeActor(actor, isPatientActor);
        var createdId = 0;
        var bookingRef = string.Empty;

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var service = await db.ClinicServices
                .AsNoTracking()
                .Include(s => s.ServiceDoctors)
                .FirstOrDefaultAsync(s => s.Id == request.ClinicServiceId);
            if (service is null)
            {
                return new AppointmentResult(false, "Selected service was not found.");
            }

            if (!service.IsActive)
            {
                return new AppointmentResult(false, "Selected service is no longer active.");
            }

            if (service.IsGroupService)
            {
                return new AppointmentResult(false, $"{service.Name} is a group service. Please book a seat in an existing group session.");
            }

            var startTime = request.StartTime;
            var endTime = startTime.AddMinutes(service.DurationMinutes);

            var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
                startTime, endTime, requireFuture: true, now: referenceNow);
            if (timeErrors.Count > 0)
            {
                return new AppointmentResult(false, string.Join(" ", timeErrors), IsConflict: true);
            }

            var patientExists = await db.Patients.AnyAsync(p => p.Id == request.PatientId);
            if (!patientExists)
            {
                return new AppointmentResult(false, "Selected patient was not found.");
            }

            var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == request.DoctorId);
            if (doctor is null)
            {
                return new AppointmentResult(false, "Selected doctor was not found.");
            }

            if (!doctor.IsActive)
            {
                return new AppointmentResult(false, "Inactive doctors cannot receive new bookings.");
            }

            var ruleEval = await _bookingRuleService.EvaluateAsync(
                service,
                request.DoctorId,
                request.PatientId,
                isPatientActor,
                startTime: startTime,
                globalMinimumNoticeMinutes: availability.MinimumNoticeMinutes,
                globalBookingWindowDays: availability.BookingWindowDays,
                now: referenceNow,
                staffOverrideReason: isPatientActor ? null : ruleOverrideReason);
            if (!ruleEval.IsAllowed)
            {
                return new AppointmentResult(false, ruleEval.Error);
            }

            var scheduleError = await availability.ValidateDoctorScheduleAsync(
                request.DoctorId, startTime, endTime);
            if (scheduleError is not null)
            {
                return new AppointmentResult(false, scheduleError, IsConflict: true);
            }

            var conflict = await availability.FindConflictAsync(
                request.DoctorId,
                request.PatientId,
                startTime,
                endTime,
                hidePatientDetails: isPatientActor);
            if (conflict is not null)
            {
                return new AppointmentResult(false, conflict, IsConflict: true);
            }

            PatientPackage? reservedPackage = null;
            if (request.PatientPackageId.HasValue)
            {
                var pkgRes = await PackageService.ReserveSessionInTransactionAsync(
                    db,
                    request.PatientPackageId.Value,
                    request.PatientId,
                    service.Id,
                    DateOnly.FromDateTime(referenceNow));
                if (!pkgRes.Success)
                {
                    return new AppointmentResult(false, pkgRes.Error, IsConflict: true);
                }

                reservedPackage = pkgRes.Package;
            }

            var isAutoConfirmed = isPatientActor && service.ApprovalMode == ServiceApprovalMode.AutoConfirm;
            initialStatus = !isPatientActor || isAutoConfirmed
                ? AppointmentStatus.Confirmed
                : AppointmentStatus.Pending;

            var historyAction = !isPatientActor
                ? "Booked"
                : isAutoConfirmed
                    ? "Auto-Confirmed"
                    : "Requested";

            var historyNotes = !isPatientActor
                ? "Booked and confirmed by clinic staff."
                : isAutoConfirmed
                    ? "Automatically confirmed according to service booking rules."
                    : "Booking request submitted by patient; awaiting clinic confirmation.";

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
                PatientId = request.PatientId,
                DoctorId = request.DoctorId,
                ClinicServiceId = service.Id,
                PatientPackageId = reservedPackage?.Id,
                PackageSessionState = reservedPackage is not null ? PackageSessionState.Reserved : PackageSessionState.None,
                StartTime = startTime,
                EndTime = endTime,
                Reason = trimmedReason,
                Status = initialStatus,
                IsOnline = service.Mode == ServiceMode.Online,
                CreatedAt = nowUtc
            };

            appointment.StatusHistory.Add(new AppointmentStatusHistory
            {
                FromStatus = null,
                ToStatus = initialStatus,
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
                ResultingStatus: initialStatus);
        });

        if (!result.Success)
        {
            return result;
        }

        var emailEvent = initialStatus == AppointmentStatus.Confirmed
            ? NotificationEventType.AppointmentConfirmed
            : NotificationEventType.AppointmentRequested;
        var warning = await TrySendNotificationAsync(createdId, emailEvent);
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> CreateAsync(
        Appointment appointment,
        bool isPatientActor = false,
        string? actor = null,
        string? ruleOverrideReason = null)
    {
        var referenceNow = clock.Now;
        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            appointment.StartTime, appointment.EndTime, requireFuture: true, now: referenceNow);
        if (timeErrors.Count > 0)
        {
            return new AppointmentResult(false, string.Join(" ", timeErrors));
        }

        var initialStatus = isPatientActor ? AppointmentStatus.Pending : AppointmentStatus.Confirmed;
        var actorLabel = NormalizeActor(actor, isPatientActor);

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var patientExists = await db.Patients.AnyAsync(p => p.Id == appointment.PatientId);
            if (!patientExists)
            {
                return new AppointmentResult(false, "Selected patient was not found.");
            }

            var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == appointment.DoctorId);
            if (doctor is null)
            {
                return new AppointmentResult(false, "Selected doctor was not found.");
            }

            if (!doctor.IsActive)
            {
                return new AppointmentResult(false, "Inactive doctors cannot receive new bookings.");
            }

            ClinicService? service = null;
            ServiceRuleEvaluation? ruleEval = null;
            if (appointment.ClinicServiceId.HasValue)
            {
                service = await db.ClinicServices
                    .AsNoTracking()
                    .Include(s => s.ServiceDoctors)
                    .FirstOrDefaultAsync(s => s.Id == appointment.ClinicServiceId.Value);
                if (service is null)
                {
                    return new AppointmentResult(false, "Selected service was not found.");
                }

                if (!service.IsActive)
                {
                    return new AppointmentResult(false, "Inactive services cannot be used for new bookings.");
                }

                if (service.IsGroupService)
                {
                    return new AppointmentResult(false, $"{service.Name} is a group service. Create or book a seat in a group session instead.");
                }

                ruleEval = await _bookingRuleService.EvaluateAsync(
                    service,
                    appointment.DoctorId,
                    appointment.PatientId,
                    isPatientActor,
                    startTime: appointment.StartTime,
                    globalMinimumNoticeMinutes: availability.MinimumNoticeMinutes,
                    globalBookingWindowDays: availability.BookingWindowDays,
                    now: referenceNow,
                    staffOverrideReason: isPatientActor ? null : ruleOverrideReason);
                if (!ruleEval.IsAllowed)
                {
                    return new AppointmentResult(false, ruleEval.Error);
                }
            }

            var scheduleError = await availability.ValidateDoctorScheduleAsync(
                appointment.DoctorId,
                appointment.StartTime,
                appointment.EndTime);
            if (scheduleError is not null)
            {
                return new AppointmentResult(false, scheduleError, IsConflict: true);
            }

            var conflict = await availability.FindConflictAsync(
                appointment.DoctorId,
                appointment.PatientId,
                appointment.StartTime,
                appointment.EndTime,
                hidePatientDetails: isPatientActor);
            if (conflict is not null)
            {
                return new AppointmentResult(false, conflict, IsConflict: true);
            }

            PatientPackage? reservedPackage = null;
            if (appointment.PatientPackageId.HasValue)
            {
                var pkgRes = await PackageService.ReserveSessionInTransactionAsync(
                    db,
                    appointment.PatientPackageId.Value,
                    appointment.PatientId,
                    appointment.ClinicServiceId,
                    DateOnly.FromDateTime(referenceNow));
                if (!pkgRes.Success)
                {
                    return new AppointmentResult(false, pkgRes.Error, IsConflict: true);
                }

                reservedPackage = pkgRes.Package;
            }

            var isAutoConfirmed = isPatientActor && service?.ApprovalMode == ServiceApprovalMode.AutoConfirm;
            initialStatus = !isPatientActor || isAutoConfirmed
                ? AppointmentStatus.Confirmed
                : AppointmentStatus.Pending;

            var historyAction = !isPatientActor
                ? "Booked"
                : isAutoConfirmed
                    ? "Auto-Confirmed"
                    : "Requested";

            var historyNotes = !isPatientActor
                ? "Booked and confirmed by clinic staff."
                : isAutoConfirmed
                    ? "Automatically confirmed according to service booking rules."
                    : "Booking request submitted by patient; awaiting clinic confirmation.";

            if (!isPatientActor && ruleEval?.OverriddenRules is { Count: > 0 } && !string.IsNullOrWhiteSpace(ruleOverrideReason))
            {
                historyNotes = $"{historyNotes} Rule override ({string.Join(", ", ruleEval.OverriddenRules)}): {ruleOverrideReason.Trim()}";
            }

            if (reservedPackage is not null)
            {
                appointment.PackageSessionState = PackageSessionState.Reserved;
                historyNotes = $"{historyNotes} 1 session reserved from package \"{reservedPackage.PackageName}\".";
            }

            var nowUtc = clock.UtcNow;
            appointment.BookingReference = await GenerateUniqueBookingReferenceAsync();
            appointment.Status = initialStatus;
            appointment.IsOnline = service?.Mode == ServiceMode.Online;
            appointment.CreatedAt = nowUtc;
            appointment.StatusHistory.Add(new AppointmentStatusHistory
            {
                FromStatus = null,
                ToStatus = initialStatus,
                Action = historyAction,
                ChangedBy = actorLabel,
                Notes = historyNotes,
                ChangedAtUtc = nowUtc
            });

            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            return new AppointmentResult(
                true,
                AppointmentId: appointment.Id,
                BookingReference: appointment.BookingReference,
                ResultingStatus: initialStatus);
        });

        if (!result.Success)
        {
            return result;
        }

        var emailEvent = initialStatus == AppointmentStatus.Confirmed
            ? NotificationEventType.AppointmentConfirmed
            : NotificationEventType.AppointmentRequested;
        var warning = await TrySendNotificationAsync(appointment.Id, emailEvent);
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> ConfirmAsync(int id, string? actor = null, string? notes = null)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return new AppointmentResult(false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.Pending)
        {
            return new AppointmentResult(false, "Only pending appointments can be confirmed.");
        }

        var previous = existing.Status;
        existing.Status = AppointmentStatus.Confirmed;
        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = previous,
            ToStatus = AppointmentStatus.Confirmed,
            Action = "Confirmed",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = string.IsNullOrWhiteSpace(notes) ? "Booking confirmed by clinic staff." : notes.Trim(),
            ChangedAtUtc = clock.UtcNow
        });

        await db.SaveChangesAsync();

        var warning = await TrySendNotificationAsync(id, NotificationEventType.AppointmentConfirmed);
        return new AppointmentResult(true, Warning: warning, AppointmentId: id, BookingReference: existing.BookingReference);
    }

    public async Task<AppointmentResult> DeclineAsync(int id, string reason, string? actor = null)
    {
        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            return new AppointmentResult(false, "Please provide a reason when declining a booking request.");
        }

        if (trimmedReason.Length > 500)
        {
            return new AppointmentResult(false, "Decline reason cannot exceed 500 characters.");
        }

        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return new AppointmentResult(false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.Pending)
        {
            return new AppointmentResult(false, "Only pending appointments can be declined.");
        }

        var previous = existing.Status;
        existing.Status = AppointmentStatus.Cancelled;
        var released = await PackageService.ReleaseReservedSessionAsync(db, existing);
        var declineNotes = released ? $"{trimmedReason} Reserved package session released." : trimmedReason;
        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = previous,
            ToStatus = AppointmentStatus.Cancelled,
            Action = "Declined",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = declineNotes,
            ChangedAtUtc = clock.UtcNow
        });

        await db.SaveChangesAsync();

        var warning = await TrySendNotificationAsync(id, NotificationEventType.AppointmentDeclined, extraNote: trimmedReason);
        if (waitlistService is not null)
        {
            await waitlistService.NotifyMatchingEntriesForFreedSlotAsync(
                existing.DoctorId,
                DateOnly.FromDateTime(existing.StartTime));
        }

        return new AppointmentResult(true, Warning: warning, AppointmentId: id, BookingReference: existing.BookingReference);
    }

    public async Task<AppointmentResult> UpdateAsync(Appointment appointment, string? actor = null)
    {
        var timeChanged = false;
        var previousSlotLabel = string.Empty;

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var existing = await db.Appointments.FindAsync(appointment.Id);
            if (existing is null)
            {
                return new AppointmentResult(false, "Appointment not found.");
            }

            if (!existing.Status.IsActive())
            {
                return new AppointmentResult(false, "Only pending or confirmed appointments can be edited.");
            }

            if (existing.GroupSessionId.HasValue)
            {
                return new AppointmentResult(false, "Group session seats follow the session's schedule and cannot be edited individually.");
            }

            timeChanged = existing.StartTime != appointment.StartTime || existing.EndTime != appointment.EndTime;
            previousSlotLabel = $"{existing.StartTime:yyyy-MM-dd HH:mm} – {existing.EndTime:HH:mm}";
            var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
                appointment.StartTime, appointment.EndTime, clock, requireFuture: timeChanged);
            if (timeErrors.Count > 0)
            {
                return new AppointmentResult(false, string.Join(" ", timeErrors));
            }

            var patientExists = await db.Patients.AnyAsync(p => p.Id == appointment.PatientId);
            if (!patientExists)
            {
                return new AppointmentResult(false, "Selected patient was not found.");
            }

            var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == appointment.DoctorId);
            if (doctor is null)
            {
                return new AppointmentResult(false, "Selected doctor was not found.");
            }

            if (existing.DoctorId != appointment.DoctorId && !doctor.IsActive)
            {
                return new AppointmentResult(false, "Inactive doctors cannot receive new bookings.");
            }

            if (appointment.ClinicServiceId.HasValue && existing.ClinicServiceId != appointment.ClinicServiceId)
            {
                var service = await db.ClinicServices.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == appointment.ClinicServiceId.Value);
                if (service is null)
                {
                    return new AppointmentResult(false, "Selected service was not found.");
                }

                if (!service.IsActive)
                {
                    return new AppointmentResult(false, "Inactive services cannot be assigned.");
                }
            }

            if (timeChanged || existing.DoctorId != appointment.DoctorId)
            {
                var scheduleError = await availability.ValidateDoctorScheduleAsync(
                    appointment.DoctorId,
                    appointment.StartTime,
                    appointment.EndTime);
                if (scheduleError is not null)
                {
                    return new AppointmentResult(false, scheduleError, IsConflict: true);
                }
            }

            var conflict = await availability.FindConflictAsync(
                appointment.DoctorId,
                appointment.PatientId,
                appointment.StartTime,
                appointment.EndTime,
                excludeAppointmentId: appointment.Id);
            if (conflict is not null)
            {
                return new AppointmentResult(false, conflict, IsConflict: true);
            }

            existing.PatientId = appointment.PatientId;
            existing.DoctorId = appointment.DoctorId;
            existing.ClinicServiceId = appointment.ClinicServiceId;
            existing.StartTime = appointment.StartTime;
            existing.EndTime = appointment.EndTime;
            existing.Reason = appointment.Reason;
            if (appointment.ClinicServiceId.HasValue)
            {
                var updatedSvc = await db.ClinicServices.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == appointment.ClinicServiceId.Value);
                if (updatedSvc is not null)
                {
                    existing.IsOnline = updatedSvc.Mode == ServiceMode.Online;
                    if (!existing.IsOnline)
                    {
                        existing.MeetingLink = null;
                    }
                }
            }

            if (timeChanged)
            {
                existing.ReminderSentAtUtc = null;
                db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
                {
                    AppointmentId = existing.Id,
                    FromStatus = existing.Status,
                    ToStatus = existing.Status,
                    Action = "Rescheduled",
                    ChangedBy = NormalizeActor(actor, isPatientActor: false),
                    Notes = $"Rescheduled from {previousSlotLabel} to {existing.StartTime:yyyy-MM-dd HH:mm} – {existing.EndTime:HH:mm}.",
                    ChangedAtUtc = clock.UtcNow
                });
            }

            await db.SaveChangesAsync();
            return new AppointmentResult(true, AppointmentId: existing.Id, BookingReference: existing.BookingReference);
        });

        if (!result.Success || !timeChanged)
        {
            return result;
        }

        var warning = await TrySendNotificationAsync(appointment.Id, NotificationEventType.AppointmentRescheduledByClinic);
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> RescheduleAsync(
        int id,
        DateTime startTime,
        DateTime endTime,
        bool isPatientActor = false,
        DateTime? now = null,
        string? actor = null)
    {
        var referenceNow = now ?? clock.Now;
        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            startTime, endTime, requireFuture: true, now: referenceNow);
        if (timeErrors.Count > 0)
        {
            return new AppointmentResult(false, string.Join(" ", timeErrors));
        }

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var existing = await db.Appointments.FindAsync(id);
            if (existing is null)
            {
                return new AppointmentResult(false, "Appointment not found.");
            }

            if (!existing.Status.IsActive())
            {
                return new AppointmentResult(false, "Only pending or confirmed appointments can be rescheduled.");
            }

            if (existing.GroupSessionId.HasValue)
            {
                return new AppointmentResult(false, "Group session seats follow the session's fixed time and cannot be rescheduled individually.");
            }

            if (isPatientActor)
            {
                var cutoffError = ValidatePatientModifyCutoff(existing.StartTime, referenceNow, "reschedule");
                if (cutoffError is not null)
                {
                    return new AppointmentResult(false, cutoffError);
                }
            }

            var scheduleError = await availability.ValidateDoctorScheduleAsync(
                existing.DoctorId,
                startTime,
                endTime);
            if (scheduleError is not null)
            {
                return new AppointmentResult(false, scheduleError, IsConflict: true);
            }

            var conflict = await availability.FindConflictAsync(
                existing.DoctorId,
                existing.PatientId,
                startTime,
                endTime,
                excludeAppointmentId: id,
                hidePatientDetails: isPatientActor);
            if (conflict is not null)
            {
                return new AppointmentResult(false, conflict, IsConflict: true);
            }

            var previousStatus = existing.Status;
            var previousSlot = $"{existing.StartTime:yyyy-MM-dd HH:mm} – {existing.EndTime:HH:mm}";
            existing.StartTime = startTime;
            existing.EndTime = endTime;
            existing.ReminderSentAtUtc = null;
            if (isPatientActor)
            {
                existing.Status = AppointmentStatus.Pending;
            }

            db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
            {
                AppointmentId = existing.Id,
                FromStatus = previousStatus,
                ToStatus = existing.Status,
                Action = "Rescheduled",
                ChangedBy = NormalizeActor(actor, isPatientActor),
                Notes = isPatientActor
                    ? $"Rescheduled by patient from {previousSlot} to {startTime:yyyy-MM-dd HH:mm} – {endTime:HH:mm}; returned to Pending."
                    : $"Rescheduled from {previousSlot} to {startTime:yyyy-MM-dd HH:mm} – {endTime:HH:mm}.",
                ChangedAtUtc = clock.UtcNow
            });

            await db.SaveChangesAsync();
            return new AppointmentResult(true, AppointmentId: existing.Id, BookingReference: existing.BookingReference);
        });

        if (!result.Success)
        {
            return result;
        }

        var warning = await TrySendNotificationAsync(
            id,
            isPatientActor ? NotificationEventType.AppointmentRescheduledByPatient : NotificationEventType.AppointmentRescheduledByClinic);
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> RescheduleSlotAsync(
        int id,
        DateTime newStartTime,
        bool isPatientActor = true,
        DateTime? now = null,
        string? actor = null)
    {
        var referenceNow = now ?? clock.Now;

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var existing = await db.Appointments
                .Include(a => a.ClinicService)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (existing is null)
            {
                return new AppointmentResult(false, "Appointment not found.");
            }

            if (!existing.Status.IsActive())
            {
                return new AppointmentResult(false, "Only pending or confirmed appointments can be rescheduled.");
            }

            if (existing.GroupSessionId.HasValue)
            {
                return new AppointmentResult(false, "Group session seats follow the session's fixed time and cannot be rescheduled individually.");
            }

            if (isPatientActor)
            {
                var cutoffError = ValidatePatientModifyCutoff(existing.StartTime, referenceNow, "reschedule");
                if (cutoffError is not null)
                {
                    return new AppointmentResult(false, cutoffError);
                }
            }

            var durationMinutes = existing.ClinicService?.DurationMinutes
                ?? (int)Math.Round((existing.EndTime - existing.StartTime).TotalMinutes);
            var newEndTime = newStartTime.AddMinutes(durationMinutes);

            if (isPatientActor)
            {
                var windowError = availability.ValidateBookingWindow(newStartTime, referenceNow);
                if (windowError is not null)
                {
                    return new AppointmentResult(false, windowError, IsConflict: true);
                }
            }

            var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
                newStartTime, newEndTime, requireFuture: true, now: referenceNow);
            if (timeErrors.Count > 0)
            {
                return new AppointmentResult(false, string.Join(" ", timeErrors), IsConflict: true);
            }

            var scheduleError = await availability.ValidateDoctorScheduleAsync(
                existing.DoctorId, newStartTime, newEndTime);
            if (scheduleError is not null)
            {
                return new AppointmentResult(false, scheduleError, IsConflict: true);
            }

            var conflict = await availability.FindConflictAsync(
                existing.DoctorId,
                existing.PatientId,
                newStartTime,
                newEndTime,
                excludeAppointmentId: id,
                hidePatientDetails: isPatientActor);
            if (conflict is not null)
            {
                return new AppointmentResult(false, conflict, IsConflict: true);
            }

            var previousStatus = existing.Status;
            var previousSlot = $"{existing.StartTime:yyyy-MM-dd HH:mm} – {existing.EndTime:HH:mm}";
            existing.StartTime = newStartTime;
            existing.EndTime = newEndTime;
            existing.ReminderSentAtUtc = null;
            if (isPatientActor)
            {
                existing.Status = AppointmentStatus.Pending;
            }

            db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
            {
                AppointmentId = existing.Id,
                FromStatus = previousStatus,
                ToStatus = existing.Status,
                Action = "Rescheduled",
                ChangedBy = NormalizeActor(actor, isPatientActor),
                Notes = isPatientActor
                    ? $"Rescheduled by patient from {previousSlot} to {newStartTime:yyyy-MM-dd HH:mm} – {newEndTime:HH:mm}; returned to Pending."
                    : $"Rescheduled from {previousSlot} to {newStartTime:yyyy-MM-dd HH:mm} – {newEndTime:HH:mm}.",
                ChangedAtUtc = clock.UtcNow
            });

            await db.SaveChangesAsync();
            return new AppointmentResult(true, AppointmentId: id, BookingReference: existing.BookingReference);
        });

        if (!result.Success)
        {
            return result;
        }

        var warning = await TrySendNotificationAsync(
            id,
            isPatientActor ? NotificationEventType.AppointmentRescheduledByPatient : NotificationEventType.AppointmentRescheduledByClinic);
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> CancelAsync(
        int id,
        bool isPatientActor = false,
        DateTime? now = null,
        string? actor = null,
        string? reason = null)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return new AppointmentResult(false, "Appointment not found.");
        }

        if (!existing.Status.IsActive())
        {
            return new AppointmentResult(false, "Only pending or confirmed appointments can be cancelled.");
        }

        var referenceNow = now ?? clock.Now;
        if (isPatientActor)
        {
            var cutoffError = ValidatePatientModifyCutoff(existing.StartTime, referenceNow, "cancel");
            if (cutoffError is not null)
            {
                return new AppointmentResult(false, cutoffError);
            }
        }

        var previous = existing.Status;
        existing.Status = AppointmentStatus.Cancelled;
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var released = await PackageService.ReleaseReservedSessionAsync(db, existing);
        var baseCancelNote = trimmedReason ?? (isPatientActor ? "Cancelled by patient." : "Cancelled by clinic staff.");
        var cancelNote = released ? $"{baseCancelNote} Reserved package session released." : baseCancelNote;
        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = previous,
            ToStatus = AppointmentStatus.Cancelled,
            Action = "Cancelled",
            ChangedBy = NormalizeActor(actor, isPatientActor),
            Notes = cancelNote,
            ChangedAtUtc = clock.UtcNow
        });

        await db.SaveChangesAsync();

        var warning = await TrySendNotificationAsync(
            id,
            isPatientActor ? NotificationEventType.AppointmentCancelledByPatient : NotificationEventType.AppointmentCancelledByClinic,
            extraNote: trimmedReason);
        if (waitlistService is not null)
        {
            await waitlistService.NotifyMatchingEntriesForFreedSlotAsync(
                existing.DoctorId,
                DateOnly.FromDateTime(existing.StartTime));
        }

        return new AppointmentResult(true, Warning: warning, AppointmentId: id, BookingReference: existing.BookingReference);
    }

    public async Task<AppointmentResult> CheckInAsync(int id, string? actor = null)
    {
        var today = clock.Today;
        int? doctorId = null;

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var existing = await db.Appointments.FindAsync(id);
            if (existing is null)
            {
                return new AppointmentResult(false, "Appointment not found.");
            }

            if (existing.Status != AppointmentStatus.Confirmed)
            {
                return new AppointmentResult(false, "Only confirmed appointments can be checked in.");
            }

            if (existing.IsOnline)
            {
                return new AppointmentResult(false, "Online appointments do not use the physical waiting queue. Start the consultation directly when ready.");
            }

            if (DateOnly.FromDateTime(existing.StartTime) != today)
            {
                return new AppointmentResult(
                    false,
                    $"Patients can only be checked in on the appointment's clinic day ({today:yyyy-MM-dd} {clock.TimeZoneId}).");
            }

            var maxQueueNumber = await db.Appointments
                .Where(a => a.DoctorId == existing.DoctorId && a.QueueDate == today && a.QueueNumber != null)
                .Select(a => a.QueueNumber)
                .MaxAsync();

            var nextQueueNumber = (maxQueueNumber ?? 0) + 1;
            var utcNow = clock.UtcNow;

            existing.Status = AppointmentStatus.Arrived;
            existing.QueueDate = today;
            existing.QueueNumber = nextQueueNumber;
            existing.ArrivedAtUtc = utcNow;

            db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
            {
                AppointmentId = existing.Id,
                FromStatus = AppointmentStatus.Confirmed,
                ToStatus = AppointmentStatus.Arrived,
                Action = "Checked In",
                ChangedBy = NormalizeActor(actor, isPatientActor: false),
                Notes = $"Checked in (Queue #{nextQueueNumber}).",
                ChangedAtUtc = utcNow
            });

            await db.SaveChangesAsync();
            doctorId = existing.DoctorId;
            return new AppointmentResult(true, AppointmentId: existing.Id, BookingReference: existing.BookingReference);
        });

        if (!result.Success || !doctorId.HasValue)
        {
            return result;
        }

        var warning = await TryNotifyNextInLineAsync(doctorId.Value, today);
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> StartConsultationAsync(int id, string? actor = null)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return new AppointmentResult(false, "Appointment not found.");
        }

        var expectedStatus = existing.IsOnline ? AppointmentStatus.Confirmed : AppointmentStatus.Arrived;
        if (existing.Status != expectedStatus)
        {
            return new AppointmentResult(
                false,
                existing.IsOnline
                    ? "Only confirmed online appointments can be moved to In Consultation."
                    : "Only arrived patients can be moved to In Consultation.");
        }

        var previousStatus = existing.Status;
        var utcNow = clock.UtcNow;
        existing.Status = AppointmentStatus.InConsultation;
        existing.ConsultationStartedAtUtc = utcNow;

        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = previousStatus,
            ToStatus = AppointmentStatus.InConsultation,
            Action = "Consultation Started",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = existing.IsOnline
                ? "Online consultation started."
                : existing.QueueNumber.HasValue
                    ? $"Consultation started (Queue #{existing.QueueNumber})."
                    : "Consultation started.",
            ChangedAtUtc = utcNow
        });

        await db.SaveChangesAsync();

        if (existing.IsOnline)
        {
            return new AppointmentResult(true, AppointmentId: existing.Id, BookingReference: existing.BookingReference);
        }

        var queueDate = existing.QueueDate ?? DateOnly.FromDateTime(existing.StartTime);
        var warning = await TryNotifyNextInLineAsync(existing.DoctorId, queueDate);
        return new AppointmentResult(true, Warning: warning, AppointmentId: existing.Id, BookingReference: existing.BookingReference);
    }

    public async Task<(bool Success, string? Error)> CompleteAsync(int id, string? actor = null)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return (false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.InConsultation)
        {
            return (false, "Only appointments currently in consultation can be marked as completed.");
        }

        var utcNow = clock.UtcNow;
        existing.Status = AppointmentStatus.Completed;
        existing.CompletedAtUtc = utcNow;
        var consumed = await PackageService.ConsumeReservedSessionAsync(db, existing);
        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = AppointmentStatus.InConsultation,
            ToStatus = AppointmentStatus.Completed,
            Action = "Completed",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = consumed ? "Marked as completed. 1 package session consumed." : "Marked as completed.",
            ChangedAtUtc = utcNow
        });

        await db.SaveChangesAsync();

        // Notification failure must never block marking a visit completed.
        await TrySendFeedbackRequestAsync(existing.Id);

        return (true, null);
    }

    public async Task<(bool Success, string? Error)> MarkNoShowAsync(int id, string? actor = null, string? notes = null)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return (false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.Confirmed)
        {
            return (false, "Only confirmed appointments can be marked as no-show.");
        }

        var graceDeadline = existing.StartTime.AddMinutes(NoShowGracePeriodMinutes);
        if (clock.Now < graceDeadline)
        {
            return (
                false,
                $"Appointments can only be marked as no-show after the {NoShowGracePeriodMinutes}-minute grace period ({graceDeadline:yyyy-MM-dd HH:mm} {clock.TimeZoneId}).");
        }

        existing.Status = AppointmentStatus.NoShow;
        var baseNoShowNote = string.IsNullOrWhiteSpace(notes) ? "Patient did not attend the appointment." : notes.Trim();
        string noShowPkgSuffix = string.Empty;
        if (existing.PatientPackageId.HasValue && existing.PackageSessionState == PackageSessionState.Reserved)
        {
            if (_options.ConsumePackageSessionOnNoShow)
            {
                if (await PackageService.ConsumeReservedSessionAsync(db, existing))
                {
                    noShowPkgSuffix = " 1 package session consumed per no-show policy.";
                }
            }
            else if (await PackageService.ReleaseReservedSessionAsync(db, existing))
            {
                noShowPkgSuffix = " Reserved package session released.";
            }
        }

        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = AppointmentStatus.Confirmed,
            ToStatus = AppointmentStatus.NoShow,
            Action = "No-Show",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = baseNoShowNote + noShowPkgSuffix,
            ChangedAtUtc = clock.UtcNow
        });

        await db.SaveChangesAsync();
        return (true, null);
    }

    private async Task<string?> TryNotifyNextInLineAsync(int doctorId, DateOnly queueDate)
    {
        var nextWaiting = await db.Appointments
            .Include(a => a.Patient)
                .ThenInclude(p => p!.User)
            .Include(a => a.Patient)
                .ThenInclude(p => p!.GuardianUser)
            .Include(a => a.Doctor)
            .Include(a => a.ClinicService)
            .Where(a =>
                a.DoctorId == doctorId &&
                a.QueueDate == queueDate &&
                a.Status == AppointmentStatus.Arrived)
            .OrderBy(a => a.QueueNumber)
            .ThenBy(a => a.ArrivedAtUtc)
            .ThenBy(a => a.Id)
            .FirstOrDefaultAsync();

        if (nextWaiting is null ||
            nextWaiting.NextInLineNotifiedAtUtc.HasValue ||
            nextWaiting.Patient is null ||
            nextWaiting.Doctor is null)
        {
            return null;
        }

        var patientName = $"{nextWaiting.Patient.FirstName} {nextWaiting.Patient.LastName}";
        var refSuffix = string.IsNullOrWhiteSpace(nextWaiting.BookingReference)
            ? string.Empty
            : $" ({nextWaiting.BookingReference})";
        var queueLabel = nextWaiting.QueueNumber.HasValue ? $"Queue #{nextWaiting.QueueNumber}" : "Next in queue";
        var subject = $"ClinicBooking: You Are Next in Line{refSuffix}";

        var body = $"""
            Hello {patientName},

            You are next in line to see {nextWaiting.Doctor.FullName} ({nextWaiting.Doctor.Specialization}).
            Please remain near the consultation area and be ready when your name is called.

            Queue Number: {queueLabel}
            Reference: {nextWaiting.BookingReference}
            Scheduled Time: {nextWaiting.StartTime:yyyy-MM-dd HH:mm} - {nextWaiting.EndTime:HH:mm} ({clock.TimeZoneId})

            Thank you,
            ClinicBooking
            """;

        var recipientEmail = PatientService.ResolveNotificationEmail(nextWaiting.Patient);
        var recipientUserId = PatientService.ResolveNotificationUserId(nextWaiting.Patient);
        var sendResult = await _notificationService.SendEmailAsync(
            NotificationEventType.QueueNextInLine,
            recipientUserId,
            recipientEmail,
            patientName,
            subject,
            body);

        if (sendResult.Sent || sendResult.SkippedByPreference)
        {
            nextWaiting.NextInLineNotifiedAtUtc = clock.UtcNow;
            await db.SaveChangesAsync();
            return null;
        }

        logger.LogError(
            "Failed to send next-in-line notification for appointment {AppointmentId}: {Error}",
            nextWaiting.Id,
            sendResult.Error);
        return "Status updated, but the next-in-line notification email could not be sent.";
    }

    private string? ValidatePatientModifyCutoff(DateTime appointmentStartTime, DateTime referenceNow, string verb)
    {
        if (appointmentStartTime <= referenceNow)
        {
            return $"You can only {verb} future appointments.";
        }

        if (PatientModifyCutoffHours > 0 && appointmentStartTime < referenceNow.AddHours(PatientModifyCutoffHours))
        {
            var hourLabel = PatientModifyCutoffHours == 1 ? "1 hour" : $"{PatientModifyCutoffHours} hours";
            return $"You can only {verb} appointments at least {hourLabel} before the scheduled time. Please contact the clinic.";
        }

        return null;
    }

    private async Task<string> GenerateUniqueBookingReferenceAsync()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var candidate = GenerateBookingReference();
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

    private static string NormalizeActor(string? actor, bool isPatientActor) =>
        string.IsNullOrWhiteSpace(actor)
            ? (isPatientActor ? Roles.Patient : Roles.Staff)
            : actor.Trim();

    private async Task TrySendFeedbackRequestAsync(int appointmentId)
    {
        var appointment = await GetByIdAsync(appointmentId);
        if (appointment?.Patient is null || appointment.Doctor is null)
        {
            return;
        }

        var patientName = $"{appointment.Patient.FirstName} {appointment.Patient.LastName}";
        var refSuffix = string.IsNullOrWhiteSpace(appointment.BookingReference)
            ? string.Empty
            : $" ({appointment.BookingReference})";
        var recipientEmail = PatientService.ResolveNotificationEmail(appointment.Patient);
        var recipientUserId = PatientService.ResolveNotificationUserId(appointment.Patient);
        var subject = $"ClinicBooking: Share Feedback on Your Visit{refSuffix}";
        var serviceLine = appointment.ClinicService is not null
            ? $"Service: {appointment.ClinicService.Name}\n"
            : string.Empty;

        var body = $"""
            Hello {patientName},

            Thank you for visiting {appointment.Doctor.FullName} ({appointment.Doctor.Specialization}).
            Your appointment has been marked as completed.

            Reference: {appointment.BookingReference}
            {serviceLine}Visit Date: {appointment.StartTime:yyyy-MM-dd HH:mm} ({clock.TimeZoneId})

            Sign in to ClinicBooking and open this appointment within {FeedbackService.FeedbackWindowDays} days to rate your experience and leave an optional comment.

            Thank you,
            ClinicBooking
            """;

        await _notificationService.SendEmailAsync(
            NotificationEventType.FeedbackRequest,
            recipientUserId,
            recipientEmail,
            patientName,
            subject,
            body);
    }

    private async Task<string?> TrySendNotificationAsync(
        int appointmentId,
        NotificationEventType eventType,
        string? extraNote = null)
    {
        var appointment = await GetByIdAsync(appointmentId);
        if (appointment?.Patient is null || appointment.Doctor is null)
        {
            return null;
        }

        var patientName = $"{appointment.Patient.FirstName} {appointment.Patient.LastName}";
        var refSuffix = string.IsNullOrWhiteSpace(appointment.BookingReference)
            ? string.Empty
            : $" ({appointment.BookingReference})";

        var actionLabel = eventType switch
        {
            NotificationEventType.AppointmentRequested => "requested",
            NotificationEventType.AppointmentConfirmed => "confirmed",
            NotificationEventType.AppointmentDeclined => "declined",
            NotificationEventType.AppointmentRescheduledByClinic or NotificationEventType.AppointmentRescheduledByPatient => "rescheduled",
            NotificationEventType.AppointmentCancelledByClinic or NotificationEventType.AppointmentCancelledByPatient => "cancelled",
            _ => "update"
        };

        var subject = eventType switch
        {
            NotificationEventType.AppointmentRequested => $"ClinicBooking: Appointment Request Received{refSuffix}",
            NotificationEventType.AppointmentConfirmed => $"ClinicBooking: Appointment Confirmed{refSuffix}",
            NotificationEventType.AppointmentDeclined => $"ClinicBooking: Appointment Request Declined{refSuffix}",
            NotificationEventType.AppointmentRescheduledByClinic or NotificationEventType.AppointmentRescheduledByPatient => $"ClinicBooking: Appointment Rescheduled{refSuffix}",
            NotificationEventType.AppointmentCancelledByClinic or NotificationEventType.AppointmentCancelledByPatient => $"ClinicBooking: Appointment Cancelled{refSuffix}",
            _ => $"ClinicBooking: Appointment Update{refSuffix}"
        };

        var intro = eventType switch
        {
            NotificationEventType.AppointmentRequested => "We have received your appointment request. Your slot is reserved while clinic staff review and confirm it.",
            NotificationEventType.AppointmentConfirmed => "Your clinic appointment has been confirmed.",
            NotificationEventType.AppointmentDeclined => "Unfortunately, your appointment request could not be confirmed and has been declined.",
            NotificationEventType.AppointmentRescheduledByClinic or NotificationEventType.AppointmentRescheduledByPatient => appointment.Status == AppointmentStatus.Pending
                ? "Your clinic appointment has been rescheduled and is now pending clinic confirmation."
                : "Your clinic appointment has been rescheduled.",
            NotificationEventType.AppointmentCancelledByClinic or NotificationEventType.AppointmentCancelledByPatient => "Your clinic appointment has been cancelled.",
            _ => $"Your clinic appointment has been {actionLabel}."
        };

        var serviceLine = appointment.ClinicService is not null
            ? $"Service: {appointment.ClinicService.Name} ({appointment.ClinicService.DurationMinutes} min)\n"
            : string.Empty;

        var telehealthLine = appointment.IsOnline
            ? !string.IsNullOrWhiteSpace(appointment.MeetingLink)
                ? $"Visit Mode: Online\nMeeting Link: {appointment.MeetingLink}\n"
                : $"Visit Mode: Online\nMeeting Link: {TelehealthService.MissingLinkMessage}.\n"
            : string.Empty;

        var noteLine = !string.IsNullOrWhiteSpace(extraNote)
            ? eventType == NotificationEventType.AppointmentDeclined
                ? $"Decline Reason: {extraNote}\n"
                : $"Note: {extraNote}\n"
            : string.Empty;

        var body = $"""
            Hello {patientName},

            {intro}

            Patient: {patientName}
            Reference: {appointment.BookingReference}
            Doctor: {appointment.Doctor.FullName} ({appointment.Doctor.Specialization})
            {serviceLine}{telehealthLine}Date & Time: {appointment.StartTime:yyyy-MM-dd HH:mm} - {appointment.EndTime:HH:mm} ({clock.TimeZoneId})
            Reason: {appointment.Reason}
            Status: {appointment.Status.ToDisplayName()}
            {noteLine}
            Thank you,
            ClinicBooking
            """;

        var recipientEmail = PatientService.ResolveNotificationEmail(appointment.Patient);
        var recipientUserId = PatientService.ResolveNotificationUserId(appointment.Patient);
        var sendResult = await _notificationService.SendEmailAsync(
            eventType,
            recipientUserId,
            recipientEmail,
            patientName,
            subject,
            body);

        if (sendResult.Sent || sendResult.SkippedByPreference)
        {
            return null;
        }

        logger.LogError(
            "Failed to send {Action} email for appointment {AppointmentId}: {Error}",
            actionLabel,
            appointmentId,
            sendResult.Error);
        return $"The appointment was saved, but the {actionLabel} email notification could not be sent.";
    }

    private async Task<AppointmentResult> ExecuteInWriteTransactionAsync(Func<Task<AppointmentResult>> action)
    {
        if (db.Database.IsSqlite())
        {
            await db.Database.OpenConnectionAsync();
            var conn = (SqliteConnection)db.Database.GetDbConnection();
            // BEGIN IMMEDIATE acquires the write lock before checking conflicts so concurrent requests serialize.
            await using var sqliteTx = conn.BeginTransaction(IsolationLevel.Serializable, deferred: false);
            await db.Database.UseTransactionAsync(sqliteTx);
            try
            {
                var result = await action();
                if (result.Success)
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
        if (txResult.Success)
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
