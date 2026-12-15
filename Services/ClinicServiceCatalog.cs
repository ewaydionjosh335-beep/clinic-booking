using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record ServiceOperationResult(bool Success, string? Error = null, ClinicService? Service = null);

public class ClinicServiceCatalog(AppDbContext db)
{
    public Task<List<ClinicService>> GetAllAsync() =>
        db.ClinicServices
            .AsNoTracking()
            .Include(s => s.ServiceDoctors)
                .ThenInclude(sd => sd.Doctor)
            .OrderByDescending(s => s.IsActive)
            .ThenBy(s => s.Name)
            .ToListAsync();

    public Task<List<ClinicService>> GetActiveAsync() =>
        db.ClinicServices
            .AsNoTracking()
            .Include(s => s.ServiceDoctors)
            .Where(s => s.IsActive)
            .OrderBy(s => s.Name)
            .ToListAsync();

    public Task<List<ClinicService>> GetActiveIndividualAsync() =>
        db.ClinicServices
            .AsNoTracking()
            .Include(s => s.ServiceDoctors)
            .Where(s => s.IsActive && !s.IsGroupService)
            .OrderBy(s => s.Name)
            .ToListAsync();

    public Task<List<ClinicService>> GetActiveGroupServicesAsync() =>
        db.ClinicServices
            .AsNoTracking()
            .Include(s => s.ServiceDoctors)
            .Where(s => s.IsActive && s.IsGroupService)
            .OrderBy(s => s.Name)
            .ToListAsync();

    public Task<ClinicService?> GetByIdAsync(int id) =>
        db.ClinicServices
            .AsNoTracking()
            .Include(s => s.ServiceDoctors)
                .ThenInclude(sd => sd.Doctor)
            .FirstOrDefaultAsync(s => s.Id == id);

    public Task<bool> HasAppointmentsAsync(int id) =>
        db.Appointments.AnyAsync(a => a.ClinicServiceId == id);

    public async Task<ServiceOperationResult> CreateAsync(
        ClinicService service,
        IReadOnlyCollection<int>? doctorIds = null)
    {
        var validationError = await ValidateAsync(service, excludeId: null);
        if (validationError is not null)
        {
            return new ServiceOperationResult(false, validationError);
        }

        service.Name = service.Name.Trim();

        if (doctorIds is not null)
        {
            var validDoctorIds = await ResolveValidDoctorIdsAsync(doctorIds);
            service.ServiceDoctors = validDoctorIds
                .Select(docId => new ClinicServiceDoctor { DoctorId = docId })
                .ToList();
        }

        db.ClinicServices.Add(service);
        await db.SaveChangesAsync();
        return new ServiceOperationResult(true, Service: service);
    }

    public async Task<ServiceOperationResult> UpdateAsync(
        ClinicService service,
        IReadOnlyCollection<int>? doctorIds = null)
    {
        var existing = await db.ClinicServices
            .Include(s => s.ServiceDoctors)
            .FirstOrDefaultAsync(s => s.Id == service.Id);
        if (existing is null)
        {
            return new ServiceOperationResult(false, "Service not found.");
        }

        var validationError = await ValidateAsync(service, excludeId: service.Id);
        if (validationError is not null)
        {
            return new ServiceOperationResult(false, validationError);
        }

        existing.Name = service.Name.Trim();
        existing.DurationMinutes = service.DurationMinutes;
        existing.IsActive = service.IsActive;
        existing.Audience = service.Audience;
        existing.MinimumNoticeMinutesOverride = service.MinimumNoticeMinutesOverride;
        existing.MaxAdvanceDaysOverride = service.MaxAdvanceDaysOverride;
        existing.ApprovalMode = service.ApprovalMode;
        existing.AllowPatientSelfBooking = service.AllowPatientSelfBooking;
        existing.MaxActiveBookingsPerPatient = service.MaxActiveBookingsPerPatient;
        existing.IsGroupService = service.IsGroupService;
        existing.Mode = service.Mode;

        if (doctorIds is not null)
        {
            var validDoctorIds = await ResolveValidDoctorIdsAsync(doctorIds);
            var existingIds = existing.ServiceDoctors.Select(sd => sd.DoctorId).ToHashSet();

            var toRemove = existing.ServiceDoctors
                .Where(sd => !validDoctorIds.Contains(sd.DoctorId))
                .ToList();
            foreach (var item in toRemove)
            {
                existing.ServiceDoctors.Remove(item);
            }

            foreach (var docId in validDoctorIds.Where(id => !existingIds.Contains(id)))
            {
                existing.ServiceDoctors.Add(new ClinicServiceDoctor
                {
                    ClinicServiceId = existing.Id,
                    DoctorId = docId
                });
            }
        }

        await db.SaveChangesAsync();
        return new ServiceOperationResult(true, Service: existing);
    }

    public async Task<ServiceOperationResult> SetActiveAsync(int id, bool isActive)
    {
        var existing = await db.ClinicServices.FindAsync(id);
        if (existing is null)
        {
            return new ServiceOperationResult(false, "Service not found.");
        }

        existing.IsActive = isActive;
        await db.SaveChangesAsync();
        return new ServiceOperationResult(true, Service: existing);
    }

    public async Task<(bool Deleted, string? Error)> DeleteAsync(int id)
    {
        var existing = await db.ClinicServices.FindAsync(id);
        if (existing is null)
        {
            return (false, "Service not found.");
        }

        if (await db.Appointments.AnyAsync(a => a.ClinicServiceId == id))
        {
            return (false, "This service cannot be deleted because existing appointments reference it. Deactivate it instead.");
        }

        db.ClinicServices.Remove(existing);
        try
        {
            await db.SaveChangesAsync();
            return (true, null);
        }
        catch (DbUpdateException)
        {
            return (false, "This service cannot be deleted because existing appointments reference it. Deactivate it instead.");
        }
    }

    private async Task<string?> ValidateAsync(ClinicService service, int? excludeId)
    {
        var trimmedName = service.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            return "Service name is required.";
        }

        if (trimmedName.Length > 100)
        {
            return "Service name cannot exceed 100 characters.";
        }

        if (service.DurationMinutes < ClinicValidationService.MinDurationMinutes ||
            service.DurationMinutes > ClinicValidationService.MaxDurationMinutes)
        {
            return $"Service duration must be between {ClinicValidationService.MinDurationMinutes} and {ClinicValidationService.MaxDurationMinutes} minutes.";
        }

        if (service.MinimumNoticeMinutesOverride is < 0 or > 43_200)
        {
            return "Minimum notice override must be between 0 and 43,200 minutes (30 days).";
        }

        if (service.MaxAdvanceDaysOverride is < 1 or > 365)
        {
            return "Maximum advance days override must be between 1 and 365 days.";
        }

        if (service.MaxActiveBookingsPerPatient is < 1 or > 100)
        {
            return "Active booking limit per patient must be between 1 and 100.";
        }

        var lower = trimmedName.ToLowerInvariant();
        var duplicate = await db.ClinicServices
            .AsNoTracking()
            .AnyAsync(s => s.Name.ToLower() == lower && (!excludeId.HasValue || s.Id != excludeId.Value));
        if (duplicate)
        {
            return $"A service named \"{trimmedName}\" already exists.";
        }

        return null;
    }

    private async Task<HashSet<int>> ResolveValidDoctorIdsAsync(IReadOnlyCollection<int> doctorIds)
    {
        var distinctIds = doctorIds.Where(id => id > 0).Distinct().ToList();
        if (distinctIds.Count == 0)
        {
            return [];
        }

        var valid = await db.Doctors
            .AsNoTracking()
            .Where(d => distinctIds.Contains(d.Id))
            .Select(d => d.Id)
            .ToListAsync();
        return valid.ToHashSet();
    }
}
