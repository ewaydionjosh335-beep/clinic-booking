using System.Globalization;
using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record DoctorSelfProfileInput(
    string? Bio,
    string? LanguagesSpoken,
    bool AcceptingNewPatients);

public record DoctorProfileUpdateResult(
    bool Success,
    string? Error = null,
    Doctor? Doctor = null);

public class DoctorService(AppDbContext db)
{
    public const int MaxBioLength = 600;
    public const int MaxLanguagesLength = 200;
    public const decimal MaxConsultationFeePhp = 1_000_000m;

    private static readonly HashSet<string> HonorificPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "dr", "dr.", "prof", "prof.", "md", "m.d.", "mr", "mr.", "ms", "ms.", "mrs", "mrs."
    };

    public static string GetInitials(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
        {
            return "DR";
        }

        var parts = fullName
            .Split([' ', '\t', '-', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        while (parts.Count > 1 && HonorificPrefixes.Contains(parts[0]))
        {
            parts.RemoveAt(0);
        }

        if (parts.Count == 0)
        {
            return "DR";
        }

        if (parts.Count == 1)
        {
            var single = parts[0];
            return (single.Length >= 2 ? single[..2] : single).ToUpperInvariant();
        }

        return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
    }

    public static IReadOnlyList<string> ParseLanguages(string? languagesSpoken)
    {
        if (string.IsNullOrWhiteSpace(languagesSpoken))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in languagesSpoken.Split([',', ';', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    public static string? NormalizeLanguages(string? languagesSpoken)
    {
        var parsed = ParseLanguages(languagesSpoken);
        return parsed.Count == 0 ? null : string.Join(", ", parsed);
    }

    public static string? NormalizeBio(string? bio)
    {
        var trimmed = bio?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    public static string? FormatFeePhp(decimal? fee) =>
        fee.HasValue ? $"PHP {fee.Value.ToString("N2", CultureInfo.InvariantCulture)}" : null;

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
        doctor.FullName = doctor.FullName.Trim();
        doctor.Specialization = doctor.Specialization.Trim();
        doctor.Email = doctor.Email.Trim();
        doctor.Bio = NormalizeBio(doctor.Bio);
        doctor.LanguagesSpoken = NormalizeLanguages(doctor.LanguagesSpoken);
        doctor.PhotoPath = null;

        db.Doctors.Add(doctor);
        await db.SaveChangesAsync();
        return doctor;
    }

    public async Task<bool> UpdateAsync(Doctor doctor)
    {
        var result = await UpdateAdminAsync(doctor);
        return result.Success;
    }

    public async Task<DoctorProfileUpdateResult> UpdateAdminAsync(Doctor doctor)
    {
        var existing = await db.Doctors.FindAsync(doctor.Id);
        if (existing is null)
        {
            return new DoctorProfileUpdateResult(false, "Doctor not found.");
        }

        var normalizedBio = NormalizeBio(doctor.Bio);
        var normalizedLanguages = NormalizeLanguages(doctor.LanguagesSpoken);
        var validationError = ValidateProfileFields(normalizedBio, normalizedLanguages, doctor.ConsultationFeePhp);
        if (validationError is not null)
        {
            return new DoctorProfileUpdateResult(false, validationError);
        }

        existing.FullName = doctor.FullName.Trim();
        existing.Specialization = doctor.Specialization.Trim();
        existing.Email = doctor.Email.Trim();
        existing.IsActive = doctor.IsActive;
        existing.Bio = normalizedBio;
        existing.LanguagesSpoken = normalizedLanguages;
        existing.ConsultationFeePhp = doctor.ConsultationFeePhp;
        existing.AcceptingNewPatients = doctor.AcceptingNewPatients;

        await db.SaveChangesAsync();
        return new DoctorProfileUpdateResult(true, Doctor: existing);
    }

    public async Task<DoctorProfileUpdateResult> UpdateSelfProfileAsync(
        string userId,
        DoctorSelfProfileInput input)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new DoctorProfileUpdateResult(false, "Unable to identify your doctor account.");
        }

        var existing = await db.Doctors.FirstOrDefaultAsync(d => d.UserId == userId);
        if (existing is null)
        {
            return new DoctorProfileUpdateResult(false, "Your login account is not linked to a doctor profile.");
        }

        var normalizedBio = NormalizeBio(input.Bio);
        var normalizedLanguages = NormalizeLanguages(input.LanguagesSpoken);
        var validationError = ValidateProfileFields(normalizedBio, normalizedLanguages, consultationFeePhp: null);
        if (validationError is not null)
        {
            return new DoctorProfileUpdateResult(false, validationError);
        }

        // Doctors may only edit their own bio, languages, and accepting-new-patients flag.
        existing.Bio = normalizedBio;
        existing.LanguagesSpoken = normalizedLanguages;
        existing.AcceptingNewPatients = input.AcceptingNewPatients;

        await db.SaveChangesAsync();
        return new DoctorProfileUpdateResult(true, Doctor: existing);
    }

    public static string? ValidateProfileFields(
        string? normalizedBio,
        string? normalizedLanguages,
        decimal? consultationFeePhp)
    {
        if (normalizedBio is not null && normalizedBio.Length > MaxBioLength)
        {
            return $"Short bio cannot exceed {MaxBioLength} characters.";
        }

        if (normalizedLanguages is not null && normalizedLanguages.Length > MaxLanguagesLength)
        {
            return $"Languages spoken cannot exceed {MaxLanguagesLength} characters.";
        }

        if (consultationFeePhp.HasValue &&
            (consultationFeePhp.Value < 0m || consultationFeePhp.Value > MaxConsultationFeePhp))
        {
            return $"Consultation fee must be between 0 and {MaxConsultationFeePhp:N0} PHP.";
        }

        return null;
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
