using System.Data;
using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record AppointmentResult(bool Success, string? Error = null, bool IsConflict = false);

public class AppointmentService(AppDbContext db, AvailabilityService availability)
{
    public async Task<List<Appointment>> GetAllAsync(
        DateOnly? date = null,
        int? doctorId = null,
        AppointmentStatus? status = null)
    {
        var query = db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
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

        return await query
            .OrderBy(a => a.StartTime)
            .ToListAsync();
    }

    public Task<Appointment?> GetByIdAsync(int id) =>
        db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
            .FirstOrDefaultAsync(a => a.Id == id);

    public async Task<AppointmentResult> CreateAsync(Appointment appointment)
    {
        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            appointment.StartTime, appointment.EndTime, requireFuture: true);
        if (timeErrors.Count > 0)
        {
            return new AppointmentResult(false, string.Join(" ", timeErrors));
        }

        return await ExecuteInWriteTransactionAsync(async () =>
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

            var conflict = await availability.FindConflictAsync(
                appointment.DoctorId,
                appointment.PatientId,
                appointment.StartTime,
                appointment.EndTime);
            if (conflict is not null)
            {
                return new AppointmentResult(false, conflict, IsConflict: true);
            }

            appointment.Status = AppointmentStatus.Scheduled;
            appointment.CreatedAt = DateTime.UtcNow;

            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            return new AppointmentResult(true);
        });
    }

    public async Task<AppointmentResult> UpdateAsync(Appointment appointment)
    {
        return await ExecuteInWriteTransactionAsync(async () =>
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

            var timeChanged = existing.StartTime != appointment.StartTime || existing.EndTime != appointment.EndTime;
            var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
                appointment.StartTime, appointment.EndTime, requireFuture: timeChanged);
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
            existing.StartTime = appointment.StartTime;
            existing.EndTime = appointment.EndTime;
            existing.Reason = appointment.Reason;

            await db.SaveChangesAsync();
            return new AppointmentResult(true);
        });
    }

    public async Task<AppointmentResult> RescheduleAsync(int id, DateTime startTime, DateTime endTime)
    {
        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            startTime, endTime, requireFuture: true);
        if (timeErrors.Count > 0)
        {
            return new AppointmentResult(false, string.Join(" ", timeErrors));
        }

        return await ExecuteInWriteTransactionAsync(async () =>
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

            var conflict = await availability.FindConflictAsync(
                existing.DoctorId,
                existing.PatientId,
                startTime,
                endTime,
                excludeAppointmentId: id);
            if (conflict is not null)
            {
                return new AppointmentResult(false, conflict, IsConflict: true);
            }

            existing.StartTime = startTime;
            existing.EndTime = endTime;

            await db.SaveChangesAsync();
            return new AppointmentResult(true);
        });
    }

    public async Task<(bool Success, string? Error)> CancelAsync(int id)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return (false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.Scheduled)
        {
            return (false, "Only scheduled appointments can be cancelled.");
        }

        existing.Status = AppointmentStatus.Cancelled;
        await db.SaveChangesAsync();
        return (true, null);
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
