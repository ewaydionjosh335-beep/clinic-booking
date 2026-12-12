using ClinicBooking.Models;
using Microsoft.AspNetCore.Identity;

namespace ClinicBooking.Services;

public record StaffAccountDto(string Id, string Email, bool IsActive);

public class StaffService(UserManager<IdentityUser> userManager, ClinicClock clock)
{
    public bool IsDeactivated(IdentityUser? user) =>
        user?.LockoutEnd is DateTimeOffset end && end > clock.UtcNowOffset.AddYears(10);

    public async Task<List<StaffAccountDto>> GetAllAsync()
    {
        var staffUsers = await userManager.GetUsersInRoleAsync(Roles.Staff);
        var now = clock.UtcNowOffset;

        return staffUsers
            .OrderBy(u => u.Email, StringComparer.OrdinalIgnoreCase)
            .Select(u => new StaffAccountDto(
                u.Id,
                u.Email ?? u.UserName ?? string.Empty,
                IsActive: !(u.LockoutEnabled && u.LockoutEnd.HasValue && u.LockoutEnd > now)))
            .ToList();
    }

    public async Task<int> GetActiveCountAsync()
    {
        var staff = await GetAllAsync();
        return staff.Count(s => s.IsActive);
    }

    public async Task<AccountResult> CreateAsync(string email, string password)
    {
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

        var roleResult = await userManager.AddToRoleAsync(user, Roles.Staff);
        if (!roleResult.Succeeded)
        {
            await userManager.DeleteAsync(user);
            return new AccountResult(false, string.Join(" ", roleResult.Errors.Select(e => e.Description)));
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
        if (user is null || !await userManager.IsInRoleAsync(user, Roles.Staff))
        {
            return new AccountResult(false, "Staff account not found.");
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
        if (user is null || !await userManager.IsInRoleAsync(user, Roles.Staff))
        {
            return new AccountResult(false, "Staff account not found.");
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
