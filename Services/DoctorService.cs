using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public class DoctorService(AppDbContext db)
{
    public async Task<List<Doctor>> GetAllAsync(string? search = null)
    {
        var query = db.Doctors.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(d =>
                EF.Functions.Like(d.FullName, pattern) ||
                EF.Functions.Like(d.Specialization, pattern) ||
                EF.Functions.Like(d.Email, pattern));
        }

        return await query
            .OrderBy(d => d.FullName)
            .ToListAsync();
    }

    public Task<List<Doctor>> GetActiveAsync() =>
        db.Doctors.AsNoTracking()
            .Where(d => d.IsActive)
            .OrderBy(d => d.FullName)
            .ToListAsync();

    public Task<Doctor?> GetByIdAsync(int id) =>
        db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id);

    public Task<Doctor?> GetByUserIdAsync(string userId) =>
        db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.UserId == userId);

    public Task<bool> HasAppointmentsAsync(int id) =>
        db.Appointments.AnyAsync(a => a.DoctorId == id);

    public async Task<Doctor> CreateAsync(Doctor doctor)
    {
        db.Doctors.Add(doctor);
        await db.SaveChangesAsync();
        return doctor;
    }

    public async Task<bool> UpdateAsync(Doctor doctor)
    {
        var existing = await db.Doctors.FindAsync(doctor.Id);
        if (existing is null)
        {
            return false;
        }

        existing.FullName = doctor.FullName;
        existing.Specialization = doctor.Specialization;
        existing.Email = doctor.Email;
        existing.IsActive = doctor.IsActive;

        await db.SaveChangesAsync();
        return true;
    }

    public async Task<(bool Deleted, string? Error)> DeleteAsync(int id)
    {
        var doctor = await db.Doctors.FindAsync(id);
        if (doctor is null)
        {
            return (false, "Doctor not found.");
        }

        if (await db.Appointments.AnyAsync(a => a.DoctorId == id))
        {
            return (false, "This doctor cannot be deleted because they have existing appointments.");
        }

        db.Doctors.Remove(doctor);
        try
        {
            await db.SaveChangesAsync();
            return (true, null);
        }
        catch (DbUpdateException)
        {
            // Guard against a concurrent booking created between the check and delete.
            return (false, "This doctor cannot be deleted because they have existing appointments.");
        }
    }
}
