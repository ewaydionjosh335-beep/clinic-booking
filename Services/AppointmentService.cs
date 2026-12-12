using System.Data;
using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record AppointmentResult(
    bool Success,
    string? Error = null,
    bool IsConflict = false,
    string? Warning = null,
    int? AppointmentId = null);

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
    ILogger<AppointmentService> logger)
{
    public bool CanModify(Appointment appointment, bool isStaffOrAdmin) =>
        appointment.Status == AppointmentStatus.Scheduled &&
        (isStaffOrAdmin || appointment.StartTime > clock.Now);
    public async Task<List<Appointment>> GetAllAsync(
        DateOnly? date = null,
        int? doctorId = null,
        AppointmentStatus? status = null,
        int? patientId = null)
    {
        var query = db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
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

        return await query
            .OrderBy(a => a.StartTime)
            .ToListAsync();
    }

    public Task<Appointment?> GetByIdAsync(int id) =>
        db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
            .Include(a => a.ClinicService)
            .FirstOrDefaultAsync(a => a.Id == id);

    public async Task<AppointmentResult> BookSlotAsync(
        SlotBookingRequest request,
        bool isPatientActor = true,
        DateTime? now = null)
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
        var createdId = 0;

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

            var appointment = new Appointment
            {
                PatientId = request.PatientId,
                DoctorId = request.DoctorId,
                ClinicServiceId = service.Id,
                StartTime = startTime,
                EndTime = endTime,
                Reason = trimmedReason,
                Status = AppointmentStatus.Scheduled,
                CreatedAt = clock.UtcNow
            };

            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            createdId = appointment.Id;
            return new AppointmentResult(true, AppointmentId: createdId);
        });

        if (!result.Success)
        {
            return result;
        }

        var warning = await TrySendNotificationAsync(createdId, "booked");
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> CreateAsync(Appointment appointment, bool isPatientActor = false)
    {
        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            appointment.StartTime, appointment.EndTime, clock, requireFuture: true);
        if (timeErrors.Count > 0)
        {
            return new AppointmentResult(false, string.Join(" ", timeErrors));
        }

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

            appointment.Status = AppointmentStatus.Scheduled;
            appointment.CreatedAt = clock.UtcNow;

            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            return new AppointmentResult(true);
        });

        if (!result.Success)
        {
            return result;
        }

        var warning = await TrySendNotificationAsync(appointment.Id, "booked");
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> UpdateAsync(Appointment appointment)
    {
        var timeChanged = false;

        var result = await ExecuteInWriteTransactionAsync(async () =>
        {
            var existing = await db.Appointments.FindAsync(appointment.Id);
            if (existing is null)
            {
                return new AppointmentResult(false, "Appointment not found.");
            }

            if (existing.Status != AppointmentStatus.Scheduled)
            {
                return new AppointmentResult(false, "Only scheduled appointments can be edited.");
            }

            timeChanged = existing.StartTime != appointment.StartTime || existing.EndTime != appointment.EndTime;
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

            await db.SaveChangesAsync();
            return new AppointmentResult(true);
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
        DateTime? now = null)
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

            if (existing.Status != AppointmentStatus.Scheduled)
            {
                return new AppointmentResult(false, "Only scheduled appointments can be rescheduled.");
            }

            if (isPatientActor && existing.StartTime <= referenceNow)
            {
                return new AppointmentResult(false, "You can only reschedule future appointments.");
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

            existing.StartTime = startTime;
            existing.EndTime = endTime;

            await db.SaveChangesAsync();
            return new AppointmentResult(true);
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
        DateTime? now = null)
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

            if (existing.Status != AppointmentStatus.Scheduled)
            {
                return new AppointmentResult(false, "Only scheduled appointments can be rescheduled.");
            }

            if (isPatientActor && existing.StartTime <= referenceNow)
            {
                return new AppointmentResult(false, "You can only reschedule future appointments.");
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

            existing.StartTime = newStartTime;
            existing.EndTime = newEndTime;

            await db.SaveChangesAsync();
            return new AppointmentResult(true, AppointmentId: id);
        });

        if (!result.Success)
        {
            return result;
        }

        var warning = await TrySendNotificationAsync(id, "rescheduled");
        return result with { Warning = warning };
    }

    public async Task<AppointmentResult> CancelAsync(int id, bool isPatientActor = false, DateTime? now = null)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return new AppointmentResult(false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.Scheduled)
        {
            return new AppointmentResult(false, "Only scheduled appointments can be cancelled.");
        }

        if (isPatientActor && existing.StartTime <= (now ?? clock.Now))
        {
            return new AppointmentResult(false, "You can only cancel future appointments.");
        }

        existing.Status = AppointmentStatus.Cancelled;
        await db.SaveChangesAsync();

        var warning = await TrySendNotificationAsync(id, "cancelled");
        return new AppointmentResult(true, Warning: warning);
    }

    public async Task<(bool Success, string? Error)> CompleteAsync(int id)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return (false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.Scheduled)
        {
            return (false, "Only scheduled appointments can be marked as completed.");
        }

        existing.Status = AppointmentStatus.Completed;
        await db.SaveChangesAsync();
        return (true, null);
    }

    private async Task<string?> TrySendNotificationAsync(int appointmentId, string action)
    {
        var appointment = await GetByIdAsync(appointmentId);
        if (appointment?.Patient is null || appointment.Doctor is null)
        {
            return null;
        }

        var patientName = $"{appointment.Patient.FirstName} {appointment.Patient.LastName}";
        var subject = action switch
        {
            "booked" => "ClinicBooking: Appointment Confirmed",
            "rescheduled" => "ClinicBooking: Appointment Rescheduled",
            "cancelled" => "ClinicBooking: Appointment Cancelled",
            _ => "ClinicBooking: Appointment Update"
        };

        var serviceLine = appointment.ClinicService is not null
            ? $"Service: {appointment.ClinicService.Name} ({appointment.ClinicService.DurationMinutes} min)\n"
            : string.Empty;

        var body = $"""
            Hello {patientName},

            Your clinic appointment has been {action}.

            Doctor: {appointment.Doctor.FullName} ({appointment.Doctor.Specialization})
            {serviceLine}Date & Time: {appointment.StartTime:yyyy-MM-dd HH:mm} - {appointment.EndTime:HH:mm}
            Reason: {appointment.Reason}
            Status: {appointment.Status}

            Thank you,
            ClinicBooking
            """;

        try
        {
            await emailService.SendAsync(appointment.Patient.Email, patientName, subject, body);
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
