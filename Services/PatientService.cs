using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record DependentResult(bool Success, string? Error = null, Patient? Dependent = null);

public class PatientService(AppDbContext db, ClinicClock clock)
{
    public static readonly string[] AllowedRelationships =
    [
        "Child",
        "Parent",
        "Spouse",
        "Sibling",
        "Dependent"
    ];

    public static string ResolveNotificationEmail(Patient patient) =>
        !string.IsNullOrWhiteSpace(patient.GuardianUser?.Email)
            ? patient.GuardianUser.Email
            : !string.IsNullOrWhiteSpace(patient.User?.Email)
                ? patient.User.Email
                : patient.Email;

    public static string? ResolveNotificationUserId(Patient patient) =>
        !string.IsNullOrWhiteSpace(patient.GuardianUserId)
            ? patient.GuardianUserId
            : patient.UserId;

    public async Task<List<Patient>> GetAllAsync(string? search = null)
    {
        var query = db.Patients
            .AsNoTracking()
            .Include(p => p.User)
            .Include(p => p.GuardianUser)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(p =>
                EF.Functions.Like(p.FirstName, pattern) ||
                EF.Functions.Like(p.LastName, pattern) ||
                EF.Functions.Like(p.FirstName + " " + p.LastName, pattern) ||
                EF.Functions.Like(p.Email, pattern) ||
                (p.GuardianUser != null && p.GuardianUser.Email != null && EF.Functions.Like(p.GuardianUser.Email, pattern)));
        }

        return await query
            .OrderBy(p => p.LastName)
            .ThenBy(p => p.FirstName)
            .ToListAsync();
    }

    public Task<Patient?> GetByIdAsync(int id) =>
        db.Patients
            .AsNoTracking()
            .Include(p => p.User)
            .Include(p => p.GuardianUser)
            .FirstOrDefaultAsync(p => p.Id == id);

    public Task<Patient?> GetByUserIdAsync(string userId) =>
        db.Patients
            .AsNoTracking()
            .Include(p => p.User)
            .Include(p => p.GuardianUser)
            .FirstOrDefaultAsync(p => p.UserId == userId);

    public async Task<List<Patient>> GetAccountPatientsAsync(string userId)
    {
        var patients = await db.Patients
            .AsNoTracking()
            .Include(p => p.User)
            .Include(p => p.GuardianUser)
            .Where(p => p.UserId == userId || p.GuardianUserId == userId)
            .ToListAsync();

        return patients
            .OrderByDescending(p => p.UserId == userId)
            .ThenBy(p => p.FirstName)
            .ThenBy(p => p.LastName)
            .ToList();
    }

    public Task<List<int>> GetAccountPatientIdsAsync(string userId) =>
        db.Patients
            .AsNoTracking()
            .Where(p => p.UserId == userId || p.GuardianUserId == userId)
            .Select(p => p.Id)
            .ToListAsync();

    public Task<List<Patient>> GetDependentsAsync(string guardianUserId) =>
        db.Patients
            .AsNoTracking()
            .Include(p => p.GuardianUser)
            .Where(p => p.GuardianUserId == guardianUserId)
            .OrderBy(p => p.FirstName)
            .ThenBy(p => p.LastName)
            .ToListAsync();

    public Task<bool> CanAccountAccessPatientAsync(string userId, int patientId) =>
        db.Patients
            .AsNoTracking()
            .AnyAsync(p => p.Id == patientId && (p.UserId == userId || p.GuardianUserId == userId));

    public Task<bool> HasAppointmentsAsync(int id) =>
        db.Appointments.AnyAsync(a => a.PatientId == id);

    public async Task<DependentResult> AddDependentAsync(
        string guardianUserId,
        string firstName,
        string lastName,
        DateOnly dateOfBirth,
        string relationship,
        string? phone = null)
    {
        var guardianUser = await db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == guardianUserId);
        if (guardianUser is null)
        {
            return new DependentResult(false, "Account not found.");
        }

        var primaryPatient = await db.Patients
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == guardianUserId);
        if (primaryPatient is null)
        {
            return new DependentResult(false, "Your account must be linked to a primary patient profile before adding family members.");
        }

        var trimmedFirst = firstName?.Trim() ?? string.Empty;
        var trimmedLast = lastName?.Trim() ?? string.Empty;
        var trimmedRelationship = relationship?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(trimmedFirst) || trimmedFirst.Length > 50)
        {
            return new DependentResult(false, "Enter a valid first name (up to 50 characters).");
        }

        if (string.IsNullOrWhiteSpace(trimmedLast) || trimmedLast.Length > 50)
        {
            return new DependentResult(false, "Enter a valid last name (up to 50 characters).");
        }

        if (string.IsNullOrWhiteSpace(trimmedRelationship) || trimmedRelationship.Length > 40)
        {
            return new DependentResult(false, "Please select a relationship.");
        }

        var dobError = ClinicValidationService.ValidateDateOfBirth(dateOfBirth, clock);
        if (dobError is not null)
        {
            return new DependentResult(false, dobError);
        }

        var accountEmail = !string.IsNullOrWhiteSpace(guardianUser.Email)
            ? guardianUser.Email
            : primaryPatient.Email;
        var resolvedPhone = string.IsNullOrWhiteSpace(phone)
            ? primaryPatient.Phone
            : phone.Trim();

        var dependent = new Patient
        {
            FirstName = trimmedFirst,
            LastName = trimmedLast,
            Email = accountEmail,
            Phone = resolvedPhone,
            DateOfBirth = dateOfBirth,
            UserId = null,
            GuardianUserId = guardianUserId,
            Relationship = trimmedRelationship,
            CreatedAt = clock.UtcNow
        };

        db.Patients.Add(dependent);
        await db.SaveChangesAsync();
        return new DependentResult(true, Dependent: dependent);
    }

    public async Task<(bool Removed, string? Error)> RemoveDependentAsync(string guardianUserId, int dependentId)
    {
        var dependent = await db.Patients.FirstOrDefaultAsync(p => p.Id == dependentId);
        if (dependent is null)
        {
            return (false, "Family member not found.");
        }

        if (!string.Equals(dependent.GuardianUserId, guardianUserId, StringComparison.Ordinal))
        {
            return (false, "You do not have permission to remove this patient record.");
        }

        if (await db.Appointments.AnyAsync(a => a.PatientId == dependentId))
        {
            return (false, "This family member cannot be removed because they have existing appointments.");
        }

        db.Patients.Remove(dependent);
        await db.SaveChangesAsync();
        return (true, null);
    }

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
        if (existing.IsDependent && !string.IsNullOrWhiteSpace(patient.Relationship))
        {
            existing.Relationship = patient.Relationship.Trim();
        }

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
