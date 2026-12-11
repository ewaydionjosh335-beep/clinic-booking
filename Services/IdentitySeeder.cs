using ClinicBooking.Models;
using Microsoft.AspNetCore.Identity;

namespace ClinicBooking.Services;

public static class IdentitySeeder
{
    public const string DemoAdminEmail = "admin@clinic.example";
    public const string DemoStaffEmail = "staff@clinic.example";

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("IdentitySeeder");

        foreach (var role in Roles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole(role));
            }
        }

        await SeedAccountAsync(
            userManager,
            logger,
            DemoAdminEmail,
            config["SeedUsers:AdminPassword"],
            Roles.Admin,
            "SeedUsers:AdminPassword");

        await SeedAccountAsync(
            userManager,
            logger,
            DemoStaffEmail,
            config["SeedUsers:StaffPassword"],
            Roles.Staff,
            "SeedUsers:StaffPassword");
    }

    private static async Task SeedAccountAsync(
        UserManager<IdentityUser> userManager,
        ILogger logger,
        string email,
        string? password,
        string role,
        string secretKey)
    {
        var existing = await userManager.FindByEmailAsync(email);
        if (existing is not null)
        {
            if (!await userManager.IsInRoleAsync(existing, role))
            {
                await userManager.AddToRoleAsync(existing, role);
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning(
                "Skipping demo {Role} account ({Email}): user-secret '{SecretKey}' is not set.",
                role, email, secretKey);
            return;
        }

        var user = new IdentityUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            var errors = string.Join("; ", createResult.Errors.Select(e => e.Description));
            logger.LogWarning("Could not seed demo {Role} account ({Email}): {Errors}", role, email, errors);
            return;
        }

        await userManager.AddToRoleAsync(user, role);
    }
}
