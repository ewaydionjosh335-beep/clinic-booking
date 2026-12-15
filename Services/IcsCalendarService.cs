using System.Globalization;
using System.Text;
using ClinicBooking.Models;

namespace ClinicBooking.Services;

public class IcsCalendarService(ClinicClock clock)
{
    public const string ClinicName = "ClinicBooking";

    public string BuildAppointmentIcs(Appointment appointment)
    {
        ArgumentNullException.ThrowIfNull(appointment);

        var tzId = clock.IanaTimeZoneId;
        var utcOffset = clock.TimeZone.GetUtcOffset(DateTime.SpecifyKind(appointment.StartTime, DateTimeKind.Unspecified));
        var offsetText = FormatUtcOffset(utcOffset);

        var serviceName = appointment.ClinicService?.Name ?? "Clinic Appointment";
        var doctorName = appointment.Doctor?.FullName ?? $"Doctor #{appointment.DoctorId}";
        var doctorSpec = appointment.Doctor?.Specialization;
        var patientName = appointment.Patient is null
            ? $"Patient #{appointment.PatientId}"
            : $"{appointment.Patient.FirstName} {appointment.Patient.LastName}";

        var reference = string.IsNullOrWhiteSpace(appointment.BookingReference)
            ? $"APT-{appointment.Id}"
            : appointment.BookingReference;

        var uid = $"{reference}-{appointment.Id}@clinicbooking.local";
        var dtStamp = clock.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dtStart = appointment.StartTime.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        var dtEnd = appointment.EndTime.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);

        var summary = $"{ClinicName}: {serviceName} with {doctorName}";
        var doctorLine = string.IsNullOrWhiteSpace(doctorSpec) ? doctorName : $"{doctorName} ({doctorSpec})";
        var description = string.Join("\n",
            $"Clinic: {ClinicName}",
            $"Booking Reference: {reference}",
            $"Patient: {patientName}",
            $"Doctor: {doctorLine}",
            $"Service: {serviceName}",
            $"Reason: {appointment.Reason}");

        var sb = new StringBuilder();
        AppendLine(sb, "BEGIN:VCALENDAR");
        AppendLine(sb, "VERSION:2.0");
        AppendLine(sb, "PRODID:-//ClinicBooking//Clinic Appointments//EN");
        AppendLine(sb, "CALSCALE:GREGORIAN");
        AppendLine(sb, "METHOD:PUBLISH");
        AppendLine(sb, "BEGIN:VTIMEZONE");
        AppendLine(sb, $"TZID:{EscapeText(tzId)}");
        AppendLine(sb, "BEGIN:STANDARD");
        AppendLine(sb, "DTSTART:19700101T000000");
        AppendLine(sb, $"TZOFFSETFROM:{offsetText}");
        AppendLine(sb, $"TZOFFSETTO:{offsetText}");
        AppendLine(sb, "TZNAME:PST");
        AppendLine(sb, "END:STANDARD");
        AppendLine(sb, "END:VTIMEZONE");
        AppendLine(sb, "BEGIN:VEVENT");
        AppendLine(sb, $"UID:{EscapeText(uid)}");
        AppendLine(sb, $"DTSTAMP:{dtStamp}");
        AppendLine(sb, $"DTSTART;TZID={tzId}:{dtStart}");
        AppendLine(sb, $"DTEND;TZID={tzId}:{dtEnd}");
        AppendLine(sb, $"SUMMARY:{EscapeText(summary)}");
        AppendLine(sb, $"DESCRIPTION:{EscapeText(description)}");
        AppendLine(sb, $"LOCATION:{EscapeText(ClinicName)}");
        AppendLine(sb, "STATUS:CONFIRMED");
        AppendLine(sb, "END:VEVENT");
        AppendLine(sb, "END:VCALENDAR");

        return sb.ToString();
    }

    private static string FormatUtcOffset(TimeSpan offset)
    {
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var abs = offset.Duration();
        return $"{sign}{abs.Hours:D2}{abs.Minutes:D2}";
    }

    private static string EscapeText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal)
            .Replace("\r\n", "\\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\n", StringComparison.Ordinal);
    }

    private static void AppendLine(StringBuilder sb, string line)
    {
        sb.Append(line);
        sb.Append("\r\n");
    }
}
