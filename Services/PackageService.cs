using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record PackageTemplateResult(
    bool Success,
    string? Error = null,
    PackageTemplate? Template = null);

public record PatientPackageResult(
    bool Success,
    string? Error = null,
    PatientPackage? Package = null);

public record EligiblePackageOption(
    int Id,
    string PackageName,
    int RemainingSessions,
    DateOnly ExpiresOn)
{
    public string DisplayLabel =>
        $"{PackageName} ({RemainingSessions} {(RemainingSessions == 1 ? "session" : "sessions")} left, expires {ExpiresOn:yyyy-MM-dd})";
}

public class PackageService(AppDbContext db, ClinicClock clock)
{
    public const int MinSessions = 1;
    public const int MaxSessions = 200;
    public const int MinValidityDays = 1;
    public const int MaxValidityDays = 1095;
    public const int MaxCancellationReasonLength = 500;

    public static string GetStatusLabel(PatientPackage pkg, DateOnly today)
    {
        if (pkg.IsCancelled)
        {
            return "Cancelled";
        }

        if (pkg.ExpiresOn < today)
        {
            return "Expired";
        }

        if (pkg.RemainingSessions <= 0)
        {
            return "Exhausted";
        }

        return "Active";
    }

    public Task<List<PackageTemplate>> GetAllTemplatesAsync() =>
        db.PackageTemplates
            .AsNoTracking()
            .Include(t => t.CoveredServices)
                .ThenInclude(cs => cs.ClinicService)
            .OrderByDescending(t => t.IsActive)
            .ThenBy(t => t.Name)
            .ToListAsync();

    public Task<List<PackageTemplate>> GetActiveTemplatesAsync() =>
        db.PackageTemplates
            .AsNoTracking()
            .Include(t => t.CoveredServices)
                .ThenInclude(cs => cs.ClinicService)
            .Where(t => t.IsActive)
            .OrderBy(t => t.Name)
            .ToListAsync();

    public Task<PackageTemplate?> GetTemplateByIdAsync(int id) =>
        db.PackageTemplates
            .AsNoTracking()
            .Include(t => t.CoveredServices)
                .ThenInclude(cs => cs.ClinicService)
            .FirstOrDefaultAsync(t => t.Id == id);

    public async Task<PackageTemplateResult> CreateTemplateAsync(
        PackageTemplate template,
        IReadOnlyCollection<int> serviceIds)
    {
        var (error, validServiceIds) = await ValidateTemplateAsync(template, serviceIds, excludeId: null);
        if (error is not null)
        {
            return new PackageTemplateResult(false, error);
        }

        template.Name = template.Name.Trim();
        template.CoveredServices = validServiceIds
            .Select(sid => new PackageTemplateService { ClinicServiceId = sid })
            .ToList();

        db.PackageTemplates.Add(template);
        await db.SaveChangesAsync();
        return new PackageTemplateResult(true, Template: template);
    }

    public async Task<PackageTemplateResult> UpdateTemplateAsync(
        PackageTemplate template,
        IReadOnlyCollection<int> serviceIds)
    {
        var existing = await db.PackageTemplates
            .Include(t => t.CoveredServices)
            .FirstOrDefaultAsync(t => t.Id == template.Id);
        if (existing is null)
        {
            return new PackageTemplateResult(false, "Package template not found.");
        }

        var (error, validServiceIds) = await ValidateTemplateAsync(template, serviceIds, excludeId: template.Id);
        if (error is not null)
        {
            return new PackageTemplateResult(false, error);
        }

        existing.Name = template.Name.Trim();
        existing.TotalSessions = template.TotalSessions;
        existing.ValidityDays = template.ValidityDays;
        existing.IsActive = template.IsActive;

        var existingIds = existing.CoveredServices.Select(cs => cs.ClinicServiceId).ToHashSet();
        var toRemove = existing.CoveredServices
            .Where(cs => !validServiceIds.Contains(cs.ClinicServiceId))
            .ToList();
        foreach (var item in toRemove)
        {
            existing.CoveredServices.Remove(item);
        }

        foreach (var sid in validServiceIds.Where(id => !existingIds.Contains(id)))
        {
            existing.CoveredServices.Add(new PackageTemplateService
            {
                PackageTemplateId = existing.Id,
                ClinicServiceId = sid
            });
        }

        await db.SaveChangesAsync();
        return new PackageTemplateResult(true, Template: existing);
    }

    public async Task<PackageTemplateResult> SetTemplateActiveAsync(int id, bool isActive)
    {
        var existing = await db.PackageTemplates.FindAsync(id);
        if (existing is null)
        {
            return new PackageTemplateResult(false, "Package template not found.");
        }

        existing.IsActive = isActive;
        await db.SaveChangesAsync();
        return new PackageTemplateResult(true, Template: existing);
    }

    public async Task<PatientPackageResult> AssignToPatientAsync(
        int patientId,
        int templateId,
        string? actor,
        bool offlinePaymentConfirmed)
    {
        if (!offlinePaymentConfirmed)
        {
            return new PatientPackageResult(
                false,
                "Please confirm that offline payment has been received at the clinic before assigning a package.");
        }

        var patient = await db.Patients
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == patientId);
        if (patient is null)
        {
            return new PatientPackageResult(false, "Selected patient record was not found.");
        }

        var template = await db.PackageTemplates
            .AsNoTracking()
            .Include(t => t.CoveredServices)
            .FirstOrDefaultAsync(t => t.Id == templateId);
        if (template is null)
        {
            return new PatientPackageResult(false, "Selected package template was not found.");
        }

        if (!template.IsActive)
        {
            return new PatientPackageResult(false, "Inactive package templates cannot be assigned.");
        }

        if (template.CoveredServices.Count == 0)
        {
            return new PatientPackageResult(false, "Package template must cover at least one service before assignment.");
        }

        var assignedDate = clock.Today;
        var expiresOn = assignedDate.AddDays(template.ValidityDays);
        var normalizedActor = string.IsNullOrWhiteSpace(actor) ? Roles.Staff : actor.Trim();

        var pkg = new PatientPackage
        {
            PackageTemplateId = template.Id,
            PatientId = patient.Id,
            PackageName = template.Name,
            TotalSessions = template.TotalSessions,
            ReservedSessions = 0,
            ConsumedSessions = 0,
            AssignedDate = assignedDate,
            ExpiresOn = expiresOn,
            AssignedBy = normalizedActor,
            AssignedAtUtc = clock.UtcNow,
            IsCancelled = false
        };

        db.PatientPackages.Add(pkg);
        await db.SaveChangesAsync();
        return new PatientPackageResult(true, Package: pkg);
    }

    public async Task<PatientPackageResult> CancelPatientPackageAsync(
        int patientPackageId,
        string? reason,
        string? actor)
    {
        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            return new PatientPackageResult(false, "Please provide a reason for cancelling this package.");
        }

        if (trimmedReason.Length > MaxCancellationReasonLength)
        {
            return new PatientPackageResult(
                false,
                $"Cancellation reason cannot exceed {MaxCancellationReasonLength} characters.");
        }

        var pkg = await db.PatientPackages.FirstOrDefaultAsync(p => p.Id == patientPackageId);
        if (pkg is null)
        {
            return new PatientPackageResult(false, "Assigned package not found.");
        }

        if (pkg.IsCancelled)
        {
            return new PatientPackageResult(false, "This package is already cancelled.");
        }

        pkg.IsCancelled = true;
        pkg.CancellationReason = trimmedReason;
        pkg.CancelledBy = string.IsNullOrWhiteSpace(actor) ? Roles.Admin : actor.Trim();
        pkg.CancelledAtUtc = clock.UtcNow;

        await db.SaveChangesAsync();
        return new PatientPackageResult(true, Package: pkg);
    }

    public async Task<List<PatientPackage>> GetAllAssignedAsync(
        int? patientId = null,
        string? status = null)
    {
        var query = db.PatientPackages
            .AsNoTracking()
            .Include(pp => pp.Patient)
                .ThenInclude(p => p!.GuardianUser)
            .Include(pp => pp.PackageTemplate)
                .ThenInclude(t => t!.CoveredServices)
                    .ThenInclude(cs => cs.ClinicService)
            .AsQueryable();

        if (patientId.HasValue && patientId.Value > 0)
        {
            query = query.Where(pp => pp.PatientId == patientId.Value);
        }

        var list = await query
            .OrderByDescending(pp => pp.AssignedAtUtc)
            .ThenByDescending(pp => pp.Id)
            .ToListAsync();

        if (string.IsNullOrWhiteSpace(status) || string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
        {
            return list;
        }

        var today = clock.Today;
        return list
            .Where(pp => string.Equals(GetStatusLabel(pp, today), status.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public async Task<List<PatientPackage>> GetForPatientsAsync(IReadOnlyCollection<int> patientIds)
    {
        if (patientIds.Count == 0)
        {
            return [];
        }

        return await db.PatientPackages
            .AsNoTracking()
            .Include(pp => pp.Patient)
            .Include(pp => pp.PackageTemplate)
                .ThenInclude(t => t!.CoveredServices)
                    .ThenInclude(cs => cs.ClinicService)
            .Where(pp => patientIds.Contains(pp.PatientId))
            .OrderBy(pp => pp.IsCancelled ? 1 : 0)
            .ThenBy(pp => pp.ExpiresOn)
            .ThenByDescending(pp => pp.AssignedAtUtc)
            .ToListAsync();
    }

    public async Task<List<EligiblePackageOption>> GetEligibleForBookingAsync(
        int patientId,
        int clinicServiceId,
        DateOnly? today = null)
    {
        if (patientId <= 0 || clinicServiceId <= 0)
        {
            return [];
        }

        var referenceDate = today ?? clock.Today;

        var candidates = await db.PatientPackages
            .AsNoTracking()
            .Include(pp => pp.PackageTemplate)
                .ThenInclude(t => t!.CoveredServices)
            .Where(pp =>
                pp.PatientId == patientId &&
                !pp.IsCancelled &&
                pp.ExpiresOn >= referenceDate &&
                pp.TotalSessions - pp.ReservedSessions - pp.ConsumedSessions > 0 &&
                pp.PackageTemplate != null &&
                pp.PackageTemplate.CoveredServices.Any(cs => cs.ClinicServiceId == clinicServiceId))
            .OrderBy(pp => pp.ExpiresOn)
            .ThenBy(pp => pp.Id)
            .ToListAsync();

        return candidates
            .Where(pp => pp.RemainingSessions > 0)
            .Select(pp => new EligiblePackageOption(
                pp.Id,
                pp.PackageName,
                pp.RemainingSessions,
                pp.ExpiresOn))
            .ToList();
    }

    public static async Task<(bool Success, PatientPackage? Package, string? Error)> ReserveSessionInTransactionAsync(
        AppDbContext db,
        int patientPackageId,
        int patientId,
        int? clinicServiceId,
        DateOnly today)
    {
        if (!clinicServiceId.HasValue)
        {
            return (false, null, "A service must be selected to use a package.");
        }

        var pkg = await db.PatientPackages
            .Include(pp => pp.PackageTemplate)
                .ThenInclude(t => t!.CoveredServices)
            .FirstOrDefaultAsync(pp => pp.Id == patientPackageId);

        if (pkg is null)
        {
            return (false, null, "Selected package was not found.");
        }

        if (pkg.PatientId != patientId)
        {
            return (false, null, "This package belongs to a different patient record and cannot be shared.");
        }

        if (pkg.IsCancelled)
        {
            return (false, null, "This package has been cancelled and cannot be used.");
        }

        if (pkg.ExpiresOn < today)
        {
            return (false, null, "This package has expired and cannot be used.");
        }

        var coversService = pkg.PackageTemplate?.CoveredServices
            .Any(cs => cs.ClinicServiceId == clinicServiceId.Value) ?? false;
        if (!coversService)
        {
            return (false, null, "This package does not cover the selected service.");
        }

        if (pkg.RemainingSessions <= 0)
        {
            return (false, null, "This package has no remaining sessions.");
        }

        pkg.ReservedSessions += 1;
        return (true, pkg, null);
    }

    public static async Task<bool> ConsumeReservedSessionAsync(AppDbContext db, Appointment appointment)
    {
        if (!appointment.PatientPackageId.HasValue ||
            appointment.PackageSessionState != PackageSessionState.Reserved)
        {
            return false;
        }

        var pkg = await db.PatientPackages.FirstOrDefaultAsync(p => p.Id == appointment.PatientPackageId.Value);
        if (pkg is null)
        {
            return false;
        }

        pkg.ReservedSessions = Math.Max(0, pkg.ReservedSessions - 1);
        pkg.ConsumedSessions += 1;
        appointment.PackageSessionState = PackageSessionState.Consumed;
        return true;
    }

    public static async Task<bool> ReleaseReservedSessionAsync(AppDbContext db, Appointment appointment)
    {
        if (!appointment.PatientPackageId.HasValue ||
            appointment.PackageSessionState != PackageSessionState.Reserved)
        {
            return false;
        }

        var pkg = await db.PatientPackages.FirstOrDefaultAsync(p => p.Id == appointment.PatientPackageId.Value);
        if (pkg is null)
        {
            return false;
        }

        pkg.ReservedSessions = Math.Max(0, pkg.ReservedSessions - 1);
        appointment.PackageSessionState = PackageSessionState.Released;
        return true;
    }

    private async Task<(string? Error, HashSet<int> ValidServiceIds)> ValidateTemplateAsync(
        PackageTemplate template,
        IReadOnlyCollection<int> serviceIds,
        int? excludeId)
    {
        var trimmedName = template.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            return ("Package name is required.", []);
        }

        if (trimmedName.Length > 120)
        {
            return ("Package name cannot exceed 120 characters.", []);
        }

        if (template.TotalSessions < MinSessions || template.TotalSessions > MaxSessions)
        {
            return ($"Number of sessions must be between {MinSessions} and {MaxSessions}.", []);
        }

        if (template.ValidityDays < MinValidityDays || template.ValidityDays > MaxValidityDays)
        {
            return ($"Validity must be between {MinValidityDays} and {MaxValidityDays} days.", []);
        }

        var lower = trimmedName.ToLowerInvariant();
        var duplicate = await db.PackageTemplates
            .AsNoTracking()
            .AnyAsync(t => t.Name.ToLower() == lower && (!excludeId.HasValue || t.Id != excludeId.Value));
        if (duplicate)
        {
            return ($"A package template named \"{trimmedName}\" already exists.", []);
        }

        var distinctIds = serviceIds.Where(id => id > 0).Distinct().ToList();
        if (distinctIds.Count == 0)
        {
            return ("Please select at least one service covered by this package.", []);
        }

        var validServiceIds = await db.ClinicServices
            .AsNoTracking()
            .Where(s => distinctIds.Contains(s.Id))
            .Select(s => s.Id)
            .ToListAsync();

        if (validServiceIds.Count == 0)
        {
            return ("Please select at least one valid service covered by this package.", []);
        }

        return (null, validServiceIds.ToHashSet());
    }
}
