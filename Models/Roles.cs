using System.Security.Claims;

namespace ClinicBooking.Models;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Staff = "Staff";
    public const string Patient = "Patient";
    public const string AdminOrStaff = $"{Admin},{Staff}";

    public static readonly string[] All = [Admin, Staff, Patient];

    public static bool IsStaffOrAdmin(this ClaimsPrincipal user) =>
        user.IsInRole(Admin) || user.IsInRole(Staff);

    public static string? GetUserId(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier);
}
