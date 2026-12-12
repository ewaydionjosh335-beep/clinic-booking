using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public class PatientService(AppDbContext db, ClinicClock clock)
{
    public async Task<List<Patient>> GetAllAsync(string? search = null)
    {
        var query = db.Patients.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(p =>
                EF.Functions.Like(p.FirstName, pattern) ||
                EF.Functions.Like(p.LastName, pattern) ||
                EF.Functions.Like(p.FirstName + " " + p.LastName, pattern) ||
                EF.Functions.Like(p.Email, pattern));
        }

        return await query
            .OrderBy(p => p.LastName)
            .ThenBy(p => p.FirstName)
            .ToListAsync();
    }

    public Task<Patient?> GetByIdAsync(int id) =>
        db.Patients.AsNoTracking().Include(p => p.User).FirstOrDefaultAsync(p => p.Id == id);

    public Task<Patient?> GetByUserIdAsync(string userId) =>
        db.Patients.AsNoTracking().Include(p => p.User).FirstOrDefaultAsync(p => p.UserId == userId);

    public Task<bool> HasAppointmentsAsync(int id) =>
        db.Appointments.AnyAsync(a => a.PatientId == id);

    public async Task<Patient> CreateAsync(Patient patient)
    {
        patient.CreatedAt = clock.UtcNow;
        db.Patients.Add(patient);
        await db.SaveChangesAsync();
        return patient;
    }

    public async Task<bool> UpdateAsync(Patient patient)
    {
        var existing = await db.Patients.FindAsync(patient.Id);
        if (existing is null)
        {
            return false;
        }

        existing.FirstName = patient.FirstName;
        existing.LastName = patient.LastName;
        existing.Email = patient.Email;
        existing.Phone = patient.Phone;
        existing.DateOfBirth = patient.DateOfBirth;

        await db.SaveChangesAsync();
        return true;
    }

    public async Task<(bool Deleted, string? Error)> DeleteAsync(int id)
    {
        var patient = await db.Patients.FindAsync(id);
        if (patient is null)
        {
            return (false, "Patient not found.");
        }

        if (await db.Appointments.AnyAsync(a => a.PatientId == id))
        {
            return (false, "This patient cannot be deleted because they have existing appointments.");
        }

        db.Patients.Remove(patient);
        try
        {
            await db.SaveChangesAsync();
            return (true, null);
        }
        catch (DbUpdateException)
        {
            // Guard against a concurrent booking created between the check and delete.
            return (false, "This patient cannot be deleted because they have existing appointments.");
        }
    }
}
