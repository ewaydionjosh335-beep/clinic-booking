using System.Data;
using System.Security.Cryptography;
using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ClinicBooking.Services;

public record AppointmentResult(
    bool Success,
    string? Error = null,
    bool IsConflict = false,
    string? Warning = null,
    int? AppointmentId = null,
    string? BookingReference = null);

public record SlotBookingRequest(
    int PatientId,
    int DoctorId,
    int ClinicServiceId,
    DateTime StartTime,
    string Reason);

public class AppointmentService(
    AppDbContext db,
    AvailabilityService availability,
    IEmailService emailService,
    ClinicClock clock,
    ILogger<AppointmentService> logger,
    IOptions<ClinicOptions>? options = null,
    WaitlistService? waitlistService = null)
{
    private const string ReferenceAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private readonly ClinicOptions _options = options?.Value ?? new ClinicOptions();

    public int PatientModifyCutoffHours => Math.Max(0, _options.PatientModifyCutoffHours);
    public int NoShowGracePeriodMinutes => Math.Max(0, _options.NoShowGracePeriodMinutes);

    public bool CanCheckIn(Appointment appointment, DateOnly? today = null) =>
        appointment.Status == AppointmentStatus.Confirmed &&
        DateOnly.FromDateTime(appointment.StartTime) == (today ?? clock.Today);

    public bool CanStartConsultation(Appointment appointment) =>
        appointment.Status == AppointmentStatus.Arrived;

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
            .Include(a => a.StatusHistory.OrderBy(h => h.ChangedAtUtc))
            .FirstOrDefaultAsync(a => a.Id == id);

    public async Task<AppointmentResult> BookSlotAsync(
        SlotBookingRequest request,
        bool isPatientActor = true,
        DateTime? now = null,
        string? actor = null)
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
        var historyAction = isPatientActor ? "Requested" : "Booked";
        var actorLabel = NormalizeActor(actor, isPatientActor);
        var createdId = 0;
        var bookingRef = string.Empty;

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var service = await db.ClinicServices
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == request.ClinicServiceId);
            if (service is null)
            {
                return new AppointmentResult(false, "Selected service was not found.");
            }

            if (!service.IsActive)
            {
                return new AppointmentResult(false, "Selected service is no longer active.");
            }

            var startTime = request.StartTime;
            var endTime = startTime.AddMinutes(service.DurationMinutes);

            if (isPatientActor)
            {
                var windowError = availability.ValidateBookingWindow(startTime, referenceNow);
                if (windowError is not null)
                {
                    return new AppointmentResult(false, windowError, IsConflict: true);
                }
            }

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

            bookingRef = await GenerateUniqueBookingReferenceAsync();
            var nowUtc = clock.UtcNow;

            var appointment = new Appointment
            {
                BookingReference = bookingRef,
                PatientId = request.PatientId,
                DoctorId = request.DoctorId,
                ClinicServiceId = service.Id,
                StartTime = startTime,
                EndTime = endTime,
                Reason = trimmedReason,
                Status = initialStatus,
                CreatedAt = nowUtc
            };

            appointment.StatusHistory.Add(new AppointmentStatusHistory
            {
                FromStatus = null,
                ToStatus = initialStatus,
                Action = historyAction,
                ChangedBy = actorLabel,
                Notes = isPatientActor
                    ? "Booking request submitted by patient; awaiting clinic confirmation."
                    : "Booked and confirmed by clinic staff.",
                ChangedAtUtc = nowUtc
            });

            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            createdId = appointment.Id;
            return new AppointmentResult(true, AppointmentId: createdId, BookingReference: bookingRef);
        });

        if (!result.Success)
        {
            return result;
        }

        var emailEvent = isPatientActor ? "requested" : "confirmed";
        var warning = await TrySendNotificationAsync(createdId, emailEvent);
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> CreateAsync(
        Appointment appointment,
        bool isPatientActor = false,
        string? actor = null)
    {
        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            appointment.StartTime, appointment.EndTime, clock, requireFuture: true);
        if (timeErrors.Count > 0)
        {
            return new AppointmentResult(false, string.Join(" ", timeErrors));
        }

        var initialStatus = isPatientActor ? AppointmentStatus.Pending : AppointmentStatus.Confirmed;
        var historyAction = isPatientActor ? "Requested" : "Booked";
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

            if (appointment.ClinicServiceId.HasValue)
            {
                var service = await db.ClinicServices.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == appointment.ClinicServiceId.Value);
                if (service is null)
                {
                    return new AppointmentResult(false, "Selected service was not found.");
                }

                if (!service.IsActive)
                {
                    return new AppointmentResult(false, "Inactive services cannot be used for new bookings.");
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

            var nowUtc = clock.UtcNow;
            appointment.BookingReference = await GenerateUniqueBookingReferenceAsync();
            appointment.Status = initialStatus;
            appointment.CreatedAt = nowUtc;
            appointment.StatusHistory.Add(new AppointmentStatusHistory
            {
                FromStatus = null,
                ToStatus = initialStatus,
                Action = historyAction,
                ChangedBy = actorLabel,
                Notes = isPatientActor
                    ? "Booking request submitted by patient; awaiting clinic confirmation."
                    : "Booked and confirmed by clinic staff.",
                ChangedAtUtc = nowUtc
            });

            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            return new AppointmentResult(true, AppointmentId: appointment.Id, BookingReference: appointment.BookingReference);
        });

        if (!result.Success)
        {
            return result;
        }

        var emailEvent = isPatientActor ? "requested" : "confirmed";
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

        var warning = await TrySendNotificationAsync(id, "confirmed");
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
        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = previous,
            ToStatus = AppointmentStatus.Cancelled,
            Action = "Declined",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = trimmedReason,
            ChangedAtUtc = clock.UtcNow
        });

        await db.SaveChangesAsync();

        var warning = await TrySendNotificationAsync(id, "declined", extraNote: trimmedReason);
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

        var warning = await TrySendNotificationAsync(appointment.Id, "rescheduled");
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

        var warning = await TrySendNotificationAsync(id, "rescheduled");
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

        var warning = await TrySendNotificationAsync(id, "rescheduled");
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
        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = previous,
            ToStatus = AppointmentStatus.Cancelled,
            Action = "Cancelled",
            ChangedBy = NormalizeActor(actor, isPatientActor),
            Notes = trimmedReason ?? (isPatientActor ? "Cancelled by patient." : "Cancelled by clinic staff."),
            ChangedAtUtc = clock.UtcNow
        });

        await db.SaveChangesAsync();

        var warning = await TrySendNotificationAsync(id, "cancelled", extraNote: trimmedReason);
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

        if (existing.Status != AppointmentStatus.Arrived)
        {
            return new AppointmentResult(false, "Only arrived patients can be moved to In Consultation.");
        }

        var utcNow = clock.UtcNow;
        existing.Status = AppointmentStatus.InConsultation;
        existing.ConsultationStartedAtUtc = utcNow;

        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = AppointmentStatus.Arrived,
            ToStatus = AppointmentStatus.InConsultation,
            Action = "Consultation Started",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = existing.QueueNumber.HasValue
                ? $"Consultation started (Queue #{existing.QueueNumber})."
                : "Consultation started.",
            ChangedAtUtc = utcNow
        });

        await db.SaveChangesAsync();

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

        existing.Status = AppointmentStatus.Completed;
        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = AppointmentStatus.InConsultation,
            ToStatus = AppointmentStatus.Completed,
            Action = "Completed",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = "Marked as completed.",
            ChangedAtUtc = clock.UtcNow
        });

        await db.SaveChangesAsync();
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
        db.AppointmentStatusHistories.Add(new AppointmentStatusHistory
        {
            AppointmentId = existing.Id,
            FromStatus = AppointmentStatus.Confirmed,
            ToStatus = AppointmentStatus.NoShow,
            Action = "No-Show",
            ChangedBy = NormalizeActor(actor, isPatientActor: false),
            Notes = string.IsNullOrWhiteSpace(notes) ? "Patient did not attend the appointment." : notes.Trim(),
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

        try
        {
            var recipientEmail = PatientService.ResolveNotificationEmail(nextWaiting.Patient);
            await emailService.SendAsync(recipientEmail, patientName, subject, body);
            nextWaiting.NextInLineNotifiedAtUtc = clock.UtcNow;
            await db.SaveChangesAsync();
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to send next-in-line notification for appointment {AppointmentId}",
                nextWaiting.Id);
            return "Status updated, but the next-in-line notification email could not be sent.";
        }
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

    private async Task<string?> TrySendNotificationAsync(int appointmentId, string action, string? extraNote = null)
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

        var subject = action switch
        {
            "requested" => $"ClinicBooking: Appointment Request Received{refSuffix}",
            "confirmed" => $"ClinicBooking: Appointment Confirmed{refSuffix}",
            "declined" => $"ClinicBooking: Appointment Request Declined{refSuffix}",
            "rescheduled" => $"ClinicBooking: Appointment Rescheduled{refSuffix}",
            "cancelled" => $"ClinicBooking: Appointment Cancelled{refSuffix}",
            _ => $"ClinicBooking: Appointment Update{refSuffix}"
        };

        var intro = action switch
        {
            "requested" => "We have received your appointment request. Your slot is reserved while clinic staff review and confirm it.",
            "confirmed" => "Your clinic appointment has been confirmed.",
            "declined" => "Unfortunately, your appointment request could not be confirmed and has been declined.",
            "rescheduled" => appointment.Status == AppointmentStatus.Pending
                ? "Your clinic appointment has been rescheduled and is now pending clinic confirmation."
                : "Your clinic appointment has been rescheduled.",
            "cancelled" => "Your clinic appointment has been cancelled.",
            _ => $"Your clinic appointment has been {action}."
        };

        var serviceLine = appointment.ClinicService is not null
            ? $"Service: {appointment.ClinicService.Name} ({appointment.ClinicService.DurationMinutes} min)\n"
            : string.Empty;

        var noteLine = !string.IsNullOrWhiteSpace(extraNote)
            ? action == "declined"
                ? $"Decline Reason: {extraNote}\n"
                : $"Note: {extraNote}\n"
            : string.Empty;

        var body = $"""
            Hello {patientName},

            {intro}

            Patient: {patientName}
            Reference: {appointment.BookingReference}
            Doctor: {appointment.Doctor.FullName} ({appointment.Doctor.Specialization})
            {serviceLine}Date & Time: {appointment.StartTime:yyyy-MM-dd HH:mm} - {appointment.EndTime:HH:mm} ({clock.TimeZoneId})
            Reason: {appointment.Reason}
            Status: {appointment.Status.ToDisplayName()}
            {noteLine}
            Thank you,
            ClinicBooking
            """;

        try
        {
            var recipientEmail = PatientService.ResolveNotificationEmail(appointment.Patient);
            await emailService.SendAsync(recipientEmail, patientName, subject, body);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send {Action} email for appointment {AppointmentId}", action, appointmentId);
            return $"The appointment was saved, but the {action} email notification could not be sent.";
        }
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
