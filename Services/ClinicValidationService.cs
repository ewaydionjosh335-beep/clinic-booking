namespace ClinicBooking.Services;

public static class ClinicValidationService
{
    public static readonly TimeSpan ClinicOpenTime = TimeSpan.FromHours(8);
    public static readonly TimeSpan ClinicCloseTime = TimeSpan.FromHours(17);
    public const int MinDurationMinutes = 15;
    public const int MaxDurationMinutes = 120;

    public static string? ValidateDateOfBirth(DateOnly dateOfBirth, ClinicClock clock) =>
        ValidateDateOfBirth(dateOfBirth, clock.Today);

    public static string? ValidateDateOfBirth(DateOnly dateOfBirth, DateOnly today)
    {
        return dateOfBirth > today
            ? "Date of birth cannot be in the future."
            : null;
    }

    public static List<string> ValidateAppointmentTimes(
        DateTime startTime,
        DateTime endTime,
        ClinicClock clock,
        bool requireFuture = true) =>
        ValidateAppointmentTimes(startTime, endTime, requireFuture, clock.Now);

    public static List<string> ValidateAppointmentTimes(
        DateTime startTime,
        DateTime endTime,
        bool requireFuture,
        DateTime now)
    {
        var errors = new List<string>();

        if (requireFuture && startTime <= now)
        {
            errors.Add("Appointment start time must be in the future.");
        }

        if (endTime <= startTime)
        {
            errors.Add("End time must be after start time.");
            return errors;
        }

        var durationMinutes = (endTime - startTime).TotalMinutes;
        if (durationMinutes < MinDurationMinutes || durationMinutes > MaxDurationMinutes)
        {
            errors.Add($"Appointment duration must be between {MinDurationMinutes} and {MaxDurationMinutes} minutes.");
        }

        if (startTime.DayOfWeek == DayOfWeek.Sunday ||
            endTime.Date != startTime.Date ||
            startTime.TimeOfDay < ClinicOpenTime ||
            endTime.TimeOfDay > ClinicCloseTime)
        {
            errors.Add("Appointments must be within clinic hours: Monday to Saturday, 8:00 AM to 5:00 PM.");
        }

        return errors;
    }
}
