using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record DoctorAccountDto(
    string UserId,
    string Email,
    int DoctorId,
    string DoctorName,
    string Specialization,
    bool DoctorIsActive,
    bool AccountIsActive);

public class DoctorAccountService(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    ClinicClock clock)
{
    public async Task<List<DoctorAccountDto>> GetAllAsync()
    {
        var now = clock.UtcNowOffset;
        var linkedDoctors = await db.Doctors
            .AsNoTracking()
            .Include(d => d.User)
            .Where(d => d.UserId != null && d.User != null)
            .OrderBy(d => d.FullName)
            .ToListAsync();

        return linkedDoctors
            .Select(d => new DoctorAccountDto(
                UserId: d.UserId!,
                Email: d.User!.Email ?? d.User.UserName ?? string.Empty,
                DoctorId: d.Id,
                DoctorName: d.FullName,
                Specialization: d.Specialization,
                DoctorIsActive: d.IsActive,
                AccountIsActive: !(d.User.LockoutEnabled && d.User.LockoutEnd.HasValue && d.User.LockoutEnd > now)))
            .ToList();
    }

    public Task<List<Doctor>> GetUnlinkedDoctorsAsync() =>
        db.Doctors
            .AsNoTracking()
            .Where(d => d.UserId == null)
            .OrderBy(d => d.FullName)
            .ToListAsync();

    public async Task<AccountResult> CreateAsync(int doctorId, string email, string password)
    {
        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId);
        if (doctor is null)
        {
            return new AccountResult(false, "Selected doctor was not found.");
        }

        if (!string.IsNullOrEmpty(doctor.UserId))
        {
            return new AccountResult(false, $"{doctor.FullName} already has a linked login account.");
        }

        var trimmedEmail = email.Trim();
        if (await userManager.FindByEmailAsync(trimmedEmail) is not null)
        {
            return new AccountResult(false, "An account with this email already exists.");
        }

        var user = new IdentityUser
        {
            UserName = trimmedEmail,
            Email = trimmedEmail,
            EmailConfirmed = true,
            LockoutEnabled = true
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            return new AccountResult(false, string.Join(" ", createResult.Errors.Select(e => e.Description)));
        }

        var roleResult = await userManager.AddToRoleAsync(user, Roles.Doctor);
        if (!roleResult.Succeeded)
        {
            await userManager.DeleteAsync(user);
            return new AccountResult(false, string.Join(" ", roleResult.Errors.Select(e => e.Description)));
        }

        doctor.UserId = user.Id;
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            await userManager.DeleteAsync(user);
            return new AccountResult(false, "Could not link login account to the selected doctor.");
        }

        return new AccountResult(true, User: user);
    }

    public async Task<AccountResult> DeactivateAsync(string userId, string? actingUserId = null)
    {
        if (userId == actingUserId)
        {
            return new AccountResult(false, "You cannot deactivate your own account.");
        }

        var user = await userManager.FindByIdAsync(userId);
        if (user is null || !await userManager.IsInRoleAsync(user, Roles.Doctor))
        {
            return new AccountResult(false, "Doctor account not found.");
        }

        if (await userManager.IsInRoleAsync(user, Roles.Admin))
        {
            return new AccountResult(false, "Admin accounts cannot be deactivated here.");
        }

        await userManager.SetLockoutEnabledAsync(user, true);
        var result = await userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
        if (!result.Succeeded)
        {
            return new AccountResult(false, string.Join(" ", result.Errors.Select(e => e.Description)));
        }

        await userManager.UpdateSecurityStampAsync(user);
        return new AccountResult(true, User: user);
    }

    public async Task<AccountResult> ReactivateAsync(string userId)
    {
        var user = await userManager.FindByIdAsync(userId);
        if (user is null || !await userManager.IsInRoleAsync(user, Roles.Doctor))
        {
            return new AccountResult(false, "Doctor account not found.");
        }

        var result = await userManager.SetLockoutEndDateAsync(user, null);
        if (!result.Succeeded)
        {
            return new AccountResult(false, string.Join(" ", result.Errors.Select(e => e.Description)));
        }

        await userManager.ResetAccessFailedCountAsync(user);
        return new AccountResult(true, User: user);
    }
}
