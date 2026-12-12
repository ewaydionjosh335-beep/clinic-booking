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
            .OrderByDescending(s => s.IsActive)
            .ThenBy(s => s.Name)
            .ToListAsync();

    public Task<List<ClinicService>> GetActiveAsync() =>
        db.ClinicServices
            .AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.Name)
            .ToListAsync();

    public Task<ClinicService?> GetByIdAsync(int id) =>
        db.ClinicServices
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id);

    public Task<bool> HasAppointmentsAsync(int id) =>
        db.Appointments.AnyAsync(a => a.ClinicServiceId == id);

    public async Task<ServiceOperationResult> CreateAsync(ClinicService service)
    {
        var validationError = await ValidateAsync(service, excludeId: null);
        if (validationError is not null)
        {
            return new ServiceOperationResult(false, validationError);
        }

        service.Name = service.Name.Trim();
        db.ClinicServices.Add(service);
        await db.SaveChangesAsync();
        return new ServiceOperationResult(true, Service: service);
    }

    public async Task<ServiceOperationResult> UpdateAsync(ClinicService service)
    {
        var existing = await db.ClinicServices.FindAsync(service.Id);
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
}
