using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record QueuePatientItem(
    int AppointmentId,
    string BookingReference,
    int DoctorId,
    string DoctorName,
    string DoctorSpecialization,
    string PatientName,
    string PatientEmail,
    string PatientPhone,
    string ServiceName,
    string Reason,
    DateTime StartTime,
    DateTime EndTime,
    AppointmentStatus Status,
    int QueueNumber,
    DateTime ArrivedAtClinic,
    DateTime? ConsultationStartedAtClinic,
    int WaitingMinutes,
    bool IsNextInLine);

public record DoctorQueueGroup(
    int DoctorId,
    string DoctorName,
    string Specialization,
    QueuePatientItem? InConsultation,
    IReadOnlyList<QueuePatientItem> WaitingPatients);

public record QueueBoardData(
    DateOnly ClinicDate,
    DateTime GeneratedAtClinic,
    string TimeZoneId,
    int WaitingCount,
    int InConsultationCount,
    int LongestWaitMinutes,
    string? LongestWaitPatientName,
    IReadOnlyList<DoctorQueueGroup> DoctorGroups,
    IReadOnlyList<QueuePatientItem> WaitingList,
    IReadOnlyList<QueuePatientItem> InConsultationList,
    IReadOnlyList<Appointment> ReadyToCheckInToday);

public class QueueService(AppDbContext db, ClinicClock clock)
{
    public static string FormatWaitDuration(int minutes)
    {
        if (minutes <= 0)
        {
            return "< 1 min";
        }

        if (minutes < 60)
        {
            return $"{minutes} min";
        }

        var hours = minutes / 60;
        var rem = minutes % 60;
        return rem == 0 ? $"{hours}h" : $"{hours}h {rem}m";
    }

    public async Task<QueueBoardData> GetQueueBoardAsync(int? restrictToDoctorId = null)
    {
        var today = clock.Today;
        var nowUtc = clock.UtcNow;
        var nowClinic = clock.Now;

        var queueQuery = db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
            .Include(a => a.ClinicService)
            .Where(a =>
                !a.IsOnline &&
                a.QueueDate == today &&
                (a.Status == AppointmentStatus.Arrived || a.Status == AppointmentStatus.InConsultation));

        if (restrictToDoctorId.HasValue)
        {
            queueQuery = queueQuery.Where(a => a.DoctorId == restrictToDoctorId.Value);
        }

        var queueAppointments = await queueQuery
            .OrderBy(a => a.QueueNumber)
            .ThenBy(a => a.ArrivedAtUtc)
            .ThenBy(a => a.Id)
            .ToListAsync();

        var doctorsQuery = db.Doctors.AsNoTracking().AsQueryable();
        if (restrictToDoctorId.HasValue)
        {
            doctorsQuery = doctorsQuery.Where(d => d.Id == restrictToDoctorId.Value);
        }
        else
        {
            doctorsQuery = doctorsQuery.Where(d => d.IsActive);
        }

        var doctors = await doctorsQuery
            .OrderBy(d => d.FullName)
            .ToListAsync();

        var waitingList = new List<QueuePatientItem>();
        var inConsultationList = new List<QueuePatientItem>();
        var doctorGroups = new List<DoctorQueueGroup>();

        var groupedByDoctor = queueAppointments
            .GroupBy(a => a.DoctorId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Ensure any doctor with queued appointments appears even if deactivated mid-day.
        var doctorOrder = new List<Doctor>(doctors);
        var seenDoctorIds = doctorOrder.Select(d => d.Id).ToHashSet();
        foreach (var appt in queueAppointments)
        {
            if (appt.Doctor is not null && seenDoctorIds.Add(appt.Doctor.Id))
            {
                doctorOrder.Add(appt.Doctor);
            }
        }

        foreach (var doctor in doctorOrder)
        {
            groupedByDoctor.TryGetValue(doctor.Id, out var docAppts);
            docAppts ??= [];

            var waitingAppts = docAppts
                .Where(a => a.Status == AppointmentStatus.Arrived)
                .OrderBy(a => a.QueueNumber)
                .ThenBy(a => a.ArrivedAtUtc)
                .ToList();

            var inConsultAppt = docAppts
                .Where(a => a.Status == AppointmentStatus.InConsultation)
                .OrderBy(a => a.ConsultationStartedAtUtc)
                .ThenBy(a => a.QueueNumber)
                .FirstOrDefault();

            var waitingItems = new List<QueuePatientItem>(waitingAppts.Count);
            for (var i = 0; i < waitingAppts.Count; i++)
            {
                var item = ToQueueItem(waitingAppts[i], nowUtc, isNextInLine: i == 0);
                waitingItems.Add(item);
                waitingList.Add(item);
            }

            QueuePatientItem? inConsultItem = null;
            if (inConsultAppt is not null)
            {
                inConsultItem = ToQueueItem(inConsultAppt, nowUtc, isNextInLine: false);
                inConsultationList.Add(inConsultItem);
            }

            // Include any other InConsultation rows if multiple exist for the same doctor.
            foreach (var extra in docAppts.Where(a => a.Status == AppointmentStatus.InConsultation && a.Id != inConsultAppt?.Id))
            {
                inConsultationList.Add(ToQueueItem(extra, nowUtc, isNextInLine: false));
            }

            if (restrictToDoctorId.HasValue || inConsultItem is not null || waitingItems.Count > 0)
            {
                doctorGroups.Add(new DoctorQueueGroup(
                    doctor.Id,
                    doctor.FullName,
                    doctor.Specialization,
                    inConsultItem,
                    waitingItems));
            }
        }

        waitingList = waitingList
            .OrderByDescending(i => i.WaitingMinutes)
            .ThenBy(i => i.QueueNumber)
            .ToList();

        var longestWaiting = waitingList.FirstOrDefault();
        var longestWaitMinutes = longestWaiting?.WaitingMinutes ?? 0;

        // Staff/Admin view also lists today's Confirmed appointments ready to check in.
        List<Appointment> readyToCheckIn = [];
        if (!restrictToDoctorId.HasValue)
        {
            var dayStart = today.ToDateTime(TimeOnly.MinValue);
            var dayEnd = dayStart.AddDays(1);
            readyToCheckIn = await db.Appointments
                .AsNoTracking()
                .Include(a => a.Patient)
                .Include(a => a.Doctor)
                .Include(a => a.ClinicService)
                .Where(a =>
                    !a.IsOnline &&
                    a.Status == AppointmentStatus.Confirmed &&
                    a.StartTime >= dayStart &&
                    a.StartTime < dayEnd)
                .OrderBy(a => a.StartTime)
                .ThenBy(a => a.Id)
                .ToListAsync();
        }

        return new QueueBoardData(
            ClinicDate: today,
            GeneratedAtClinic: nowClinic,
            TimeZoneId: clock.IanaTimeZoneId,
            WaitingCount: waitingList.Count,
            InConsultationCount: inConsultationList.Count,
            LongestWaitMinutes: longestWaitMinutes,
            LongestWaitPatientName: longestWaiting?.PatientName,
            DoctorGroups: doctorGroups,
            WaitingList: waitingList,
            InConsultationList: inConsultationList,
            ReadyToCheckInToday: readyToCheckIn);
    }

    private QueuePatientItem ToQueueItem(Appointment appt, DateTime nowUtc, bool isNextInLine)
    {
        var arrivedUtc = appt.ArrivedAtUtc.HasValue
            ? DateTime.SpecifyKind(appt.ArrivedAtUtc.Value, DateTimeKind.Utc)
            : nowUtc;

        DateTime? startedUtc = appt.ConsultationStartedAtUtc.HasValue
            ? DateTime.SpecifyKind(appt.ConsultationStartedAtUtc.Value, DateTimeKind.Utc)
            : null;

        var waitEndUtc = appt.Status == AppointmentStatus.InConsultation && startedUtc.HasValue
            ? startedUtc.Value
            : nowUtc;

        var waitingMinutes = Math.Max(0, (int)Math.Floor((waitEndUtc - arrivedUtc).TotalMinutes));

        var patientName = appt.Patient is null
            ? $"Patient #{appt.PatientId}"
            : $"{appt.Patient.FirstName} {appt.Patient.LastName}";

        return new QueuePatientItem(
            AppointmentId: appt.Id,
            BookingReference: appt.BookingReference,
            DoctorId: appt.DoctorId,
            DoctorName: appt.Doctor?.FullName ?? $"Doctor #{appt.DoctorId}",
            DoctorSpecialization: appt.Doctor?.Specialization ?? string.Empty,
            PatientName: patientName,
            PatientEmail: appt.Patient?.Email ?? string.Empty,
            PatientPhone: appt.Patient?.Phone ?? string.Empty,
            ServiceName: appt.ClinicService?.Name ?? "Custom visit",
            Reason: appt.Reason,
            StartTime: appt.StartTime,
            EndTime: appt.EndTime,
            Status: appt.Status,
            QueueNumber: appt.QueueNumber ?? 0,
            ArrivedAtClinic: clock.ToClinicTime(new DateTimeOffset(arrivedUtc)),
            ConsultationStartedAtClinic: startedUtc.HasValue
                ? clock.ToClinicTime(new DateTimeOffset(startedUtc.Value))
                : null,
            WaitingMinutes: waitingMinutes,
            IsNextInLine: isNextInLine);
    }
}
