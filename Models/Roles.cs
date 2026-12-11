namespace ClinicBooking.Models;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Staff = "Staff";
    public const string Patient = "Patient";

    public static readonly string[] All = [Admin, Staff, Patient];
}
