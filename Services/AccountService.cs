using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record RegisterPatientRequest(
    string FirstName,
    string LastName,
    string Email,
    string Phone,
    DateOnly DateOfBirth,
    string Password);

public record AccountResult(bool Success, string? Error = null, IdentityUser? User = null);

public class AccountService(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    ClinicClock clock)
{
    public async Task<AccountResult> RegisterPatientAsync(RegisterPatientRequest request)
    {
        var dobError = ClinicValidationService.ValidateDateOfBirth(request.DateOfBirth, clock);
        if (dobError is not null)
        {
            return new AccountResult(false, dobError);
        }

        var email = request.Email.Trim();
        var lowerEmail = email.ToLowerInvariant();

        // Never auto-link an existing clinic patient record by email to prevent account takeover.
        var patientExists = await db.Patients
            .AsNoTracking()
            .AnyAsync(p => p.Email.ToLower() == lowerEmail);
        if (patientExists)
        {
            return new AccountResult(
                false,
                "This email already belongs to a clinic patient record. Please contact the clinic so staff can link your account.");
        }

        if (await userManager.FindByEmailAsync(email) is not null)
        {
            return new AccountResult(false, "An account with this email already exists.");
        }

        var user = new IdentityUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true
        };

        var createResult = await userManager.CreateAsync(user, request.Password);
        if (!createResult.Succeeded)
        {
            return new AccountResult(false, string.Join(" ", createResult.Errors.Select(e => e.Description)));
        }

        try
        {
            var roleResult = await userManager.AddToRoleAsync(user, Roles.Patient);
            if (!roleResult.Succeeded)
            {
                await userManager.DeleteAsync(user);
                return new AccountResult(false, string.Join(" ", roleResult.Errors.Select(e => e.Description)));
            }

            var patient = new Patient
            {
                FirstName = request.FirstName.Trim(),
                LastName = request.LastName.Trim(),
                Email = email,
                Phone = request.Phone.Trim(),
                DateOfBirth = request.DateOfBirth,
                CreatedAt = clock.UtcNow,
                UserId = user.Id
            };

            db.Patients.Add(patient);
            await db.SaveChangesAsync();
            return new AccountResult(true, User: user);
        }
        catch
        {
            await userManager.DeleteAsync(user);
            throw;
        }
    }

    public async Task<AccountResult> LinkExistingUserToPatientAsync(int patientId, string userEmail)
    {
        var patient = await db.Patients.FindAsync(patientId);
        if (patient is null)
        {
            return new AccountResult(false, "Patient not found.");
        }

        if (!string.IsNullOrEmpty(patient.UserId))
        {
            return new AccountResult(false, "This patient is already linked to a login account.");
        }

        var user = await userManager.FindByEmailAsync(userEmail.Trim());
        if (user is null)
        {
            return new AccountResult(false, "No user account was found with that email.");
        }

        if (await userManager.IsInRoleAsync(user, Roles.Admin) || await userManager.IsInRoleAsync(user, Roles.Staff))
        {
            return new AccountResult(false, "Admin or Staff accounts cannot be linked to a patient record.");
        }

        var alreadyLinked = await db.Patients.AnyAsync(p => p.UserId == user.Id);
        if (alreadyLinked)
        {
            return new AccountResult(false, "That user account is already linked to another patient.");
        }

        if (!await userManager.IsInRoleAsync(user, Roles.Patient))
        {
            await userManager.AddToRoleAsync(user, Roles.Patient);
        }

        patient.UserId = user.Id;
        await db.SaveChangesAsync();
        return new AccountResult(true, User: user);
    }

    public async Task<AccountResult> CreateAndLinkPatientLoginAsync(int patientId, string password)
    {
        var patient = await db.Patients.FindAsync(patientId);
        if (patient is null)
        {
            return new AccountResult(false, "Patient not found.");
        }

        if (!string.IsNullOrEmpty(patient.UserId))
        {
            return new AccountResult(false, "This patient is already linked to a login account.");
        }

        var email = patient.Email.Trim();
        if (await userManager.FindByEmailAsync(email) is not null)
        {
            return new AccountResult(
                false,
                "A login account with this email already exists. Use 'Link Existing Account' instead.");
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
            return new AccountResult(false, string.Join(" ", createResult.Errors.Select(e => e.Description)));
        }

        try
        {
            await userManager.AddToRoleAsync(user, Roles.Patient);
            patient.UserId = user.Id;
            await db.SaveChangesAsync();
            return new AccountResult(true, User: user);
        }
        catch
        {
            await userManager.DeleteAsync(user);
            throw;
        }
    }
}
