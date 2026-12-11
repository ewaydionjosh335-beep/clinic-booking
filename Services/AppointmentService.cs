using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public class AppointmentService(AppDbContext db)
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

    public async Task<(bool Success, string? Error)> CreateAsync(Appointment appointment)
    {
        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            appointment.StartTime, appointment.EndTime, requireFuture: true);
        if (timeErrors.Count > 0)
        {
            return (false, string.Join(" ", timeErrors));
        }

        var patientExists = await db.Patients.AnyAsync(p => p.Id == appointment.PatientId);
        if (!patientExists)
        {
            return (false, "Selected patient was not found.");
        }

        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == appointment.DoctorId);
        if (doctor is null)
        {
            return (false, "Selected doctor was not found.");
        }

        if (!doctor.IsActive)
        {
            return (false, "Inactive doctors cannot receive new bookings.");
        }

        appointment.Status = AppointmentStatus.Scheduled;
        appointment.CreatedAt = DateTime.UtcNow;

        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> UpdateAsync(Appointment appointment)
    {
        var existing = await db.Appointments.FindAsync(appointment.Id);
        if (existing is null)
        {
            return (false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.Scheduled)
        {
            return (false, "Only scheduled appointments can be edited.");
        }

        var timeChanged = existing.StartTime != appointment.StartTime || existing.EndTime != appointment.EndTime;
        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            appointment.StartTime, appointment.EndTime, requireFuture: timeChanged);
        if (timeErrors.Count > 0)
        {
            return (false, string.Join(" ", timeErrors));
        }

        var patientExists = await db.Patients.AnyAsync(p => p.Id == appointment.PatientId);
        if (!patientExists)
        {
            return (false, "Selected patient was not found.");
        }

        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == appointment.DoctorId);
        if (doctor is null)
        {
            return (false, "Selected doctor was not found.");
        }

        if (existing.DoctorId != appointment.DoctorId && !doctor.IsActive)
        {
            return (false, "Inactive doctors cannot receive new bookings.");
        }

        existing.PatientId = appointment.PatientId;
        existing.DoctorId = appointment.DoctorId;
        existing.StartTime = appointment.StartTime;
        existing.EndTime = appointment.EndTime;
        existing.Reason = appointment.Reason;

        await db.SaveChangesAsync();
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> RescheduleAsync(int id, DateTime startTime, DateTime endTime)
    {
        var existing = await db.Appointments.FindAsync(id);
        if (existing is null)
        {
            return (false, "Appointment not found.");
        }

        if (existing.Status != AppointmentStatus.Scheduled)
        {
            return (false, "Only scheduled appointments can be rescheduled.");
        }

        var timeErrors = ClinicValidationService.ValidateAppointmentTimes(
            startTime, endTime, requireFuture: true);
        if (timeErrors.Count > 0)
        {
            return (false, string.Join(" ", timeErrors));
        }

        existing.StartTime = startTime;
        existing.EndTime = endTime;

        await db.SaveChangesAsync();
        return (true, null);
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
}
