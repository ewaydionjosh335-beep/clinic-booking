using System.Globalization;
using System.Text;
using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record PeriodVolumeRow(
    DateOnly StartDate,
    DateOnly EndDate,
    string Label,
    int TotalCount,
    int CompletedCount,
    int CancelledCount,
    int NoShowCount);

public record StatusBreakdownRow(
    AppointmentStatus Status,
    string Label,
    int Count,
    decimal Percent);

public record HeatmapCell(
    DayOfWeek DayOfWeek,
    int Hour,
    int Count,
    int IntensityLevel);

public record HeatmapRow(
    DayOfWeek DayOfWeek,
    string DayLabel,
    IReadOnlyList<HeatmapCell> Cells,
    int RowTotal);

public record DoctorUtilizationRow(
    int DoctorId,
    string DoctorName,
    string Specialization,
    bool IsActive,
    int AppointmentCount,
    int BookedMinutes,
    int ScheduledMinutes,
    decimal UtilizationPercent,
    int ReviewCount = 0,
    double? AverageRating = null);

public record ClinicReportData(
    DateOnly StartDate,
    DateOnly EndDate,
    int RangeDays,
    string TimeZoneId,
    bool IsWeeklyBuckets,
    int TotalAppointments,
    int CompletedCount,
    int CancelledCount,
    int NoShowCount,
    decimal CompletionRatePercent,
    decimal CancellationRatePercent,
    decimal NoShowRatePercent,
    int CheckInSampleCount,
    double? AverageWaitMinutes,
    int? LongestWaitMinutes,
    IReadOnlyList<PeriodVolumeRow> VolumeSeries,
    int MaxPeriodCount,
    IReadOnlyList<StatusBreakdownRow> StatusBreakdown,
    IReadOnlyList<int> HeatmapHours,
    IReadOnlyList<HeatmapRow> HeatmapRows,
    int MaxHeatmapCount,
    string? BusiestSlotSummary,
    IReadOnlyList<DoctorUtilizationRow> DoctorUtilization,
    int FeedbackCount = 0,
    double? AverageRating = null,
    int? MinRatingFilter = null,
    string DoctorSort = "name");

public class ReportService(AppDbContext db, ClinicClock clock)
{
    public const int DefaultRangeDays = 30;
    public const int WeeklyBucketThresholdDays = 31;

    private static readonly int[] ClinicHours = [8, 9, 10, 11, 12, 13, 14, 15, 16];

    private static readonly AppointmentStatus[] StatusOrder =
    [
        AppointmentStatus.Pending,
        AppointmentStatus.Confirmed,
        AppointmentStatus.Arrived,
        AppointmentStatus.InConsultation,
        AppointmentStatus.Completed,
        AppointmentStatus.Cancelled,
        AppointmentStatus.NoShow
    ];

    public static string NormalizeDoctorSort(string? doctorSort) =>
        doctorSort?.Trim().ToLowerInvariant() switch
        {
            "rating_desc" => "rating_desc",
            "rating_asc" => "rating_asc",
            "utilization_desc" => "utilization_desc",
            "visits_desc" => "visits_desc",
            _ => "name"
        };

    public async Task<ClinicReportData> GetReportAsync(
        DateOnly? from = null,
        DateOnly? to = null,
        int? minRating = null,
        string? doctorSort = null,
        CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        var endDate = to ?? today;
        var startDate = from ?? endDate.AddDays(-(DefaultRangeDays - 1));

        if (startDate > endDate)
        {
            (startDate, endDate) = (endDate, startDate);
        }

        var rangeDays = (endDate.DayNumber - startDate.DayNumber) + 1;
        var rangeStartDt = startDate.ToDateTime(TimeOnly.MinValue);
        var rangeEndExclusive = endDate.AddDays(1).ToDateTime(TimeOnly.MinValue);

        // Project only non-PII fields — reports never load patient names or contact details.
        var appointments = await db.Appointments
            .AsNoTracking()
            .Where(a => a.StartTime >= rangeStartDt && a.StartTime < rangeEndExclusive)
            .Select(a => new AppointmentMetricRow(
                a.Id,
                a.DoctorId,
                a.StartTime,
                a.EndTime,
                a.Status,
                a.ArrivedAtUtc,
                a.ConsultationStartedAtUtc))
            .ToListAsync(cancellationToken);

        var total = appointments.Count;
        var completed = appointments.Count(a => a.Status == AppointmentStatus.Completed);
        var cancelled = appointments.Count(a => a.Status == AppointmentStatus.Cancelled);
        var noShow = appointments.Count(a => a.Status == AppointmentStatus.NoShow);

        var completionRate = ToPercent(completed, total);
        var cancellationRate = ToPercent(cancelled, total);
        var noShowRate = ToPercent(noShow, total);

        // Waiting time metrics from check-in timestamps.
        var nowUtc = clock.UtcNow;
        var waitSamples = new List<double>();
        foreach (var appt in appointments)
        {
            if (!appt.ArrivedAtUtc.HasValue)
            {
                continue;
            }

            var arrivedUtc = DateTime.SpecifyKind(appt.ArrivedAtUtc.Value, DateTimeKind.Utc);
            DateTime? endWaitUtc = null;
            if (appt.ConsultationStartedAtUtc.HasValue)
            {
                endWaitUtc = DateTime.SpecifyKind(appt.ConsultationStartedAtUtc.Value, DateTimeKind.Utc);
            }
            else if (appt.Status == AppointmentStatus.Arrived)
            {
                endWaitUtc = nowUtc;
            }

            if (endWaitUtc.HasValue)
            {
                var minutes = Math.Max(0, (endWaitUtc.Value - arrivedUtc).TotalMinutes);
                waitSamples.Add(minutes);
            }
        }

        double? averageWait = waitSamples.Count > 0 ? Math.Round(waitSamples.Average(), 1) : null;
        int? longestWait = waitSamples.Count > 0 ? (int)Math.Round(waitSamples.Max()) : null;

        // Volume series (daily for <= 31 days, weekly for longer spans).
        var isWeekly = rangeDays > WeeklyBucketThresholdDays;
        var volumeSeries = BuildVolumeSeries(startDate, endDate, isWeekly, appointments);
        var maxPeriodCount = volumeSeries.Count > 0 ? volumeSeries.Max(v => v.TotalCount) : 0;

        // Status breakdown across all statuses.
        var countsByStatus = appointments
            .GroupBy(a => a.Status)
            .ToDictionary(g => g.Key, g => g.Count());
        var statusBreakdown = StatusOrder
            .Select(s =>
            {
                var count = countsByStatus.GetValueOrDefault(s, 0);
                return new StatusBreakdownRow(s, s.ToDisplayName(), count, ToPercent(count, total));
            })
            .ToList();

        // Busiest weekday & hour heatmap (non-cancelled visits reflect clinic demand).
        var (heatmapRows, maxHeatmap, busiestSummary) = BuildHeatmap(appointments);

        // Doctor utilization & ratings (non-PII aggregates only).
        var feedbackRows = await db.AppointmentFeedbacks
            .AsNoTracking()
            .Where(f => f.Appointment!.StartTime >= rangeStartDt && f.Appointment.StartTime < rangeEndExclusive)
            .Select(f => new FeedbackMetricRow(f.DoctorId, f.Rating))
            .ToListAsync(cancellationToken);

        var feedbackCount = feedbackRows.Count;
        double? clinicAverageRating = feedbackCount > 0
            ? Math.Round(feedbackRows.Average(f => (double)f.Rating), 1)
            : null;

        var normalizedMinRating = minRating is >= FeedbackService.MinRating and <= FeedbackService.MaxRating
            ? minRating
            : null;
        var normalizedDoctorSort = NormalizeDoctorSort(doctorSort);

        var utilization = await BuildDoctorUtilizationAsync(
            startDate,
            endDate,
            appointments,
            feedbackRows,
            normalizedMinRating,
            normalizedDoctorSort,
            cancellationToken);

        return new ClinicReportData(
            StartDate: startDate,
            EndDate: endDate,
            RangeDays: rangeDays,
            TimeZoneId: clock.IanaTimeZoneId,
            IsWeeklyBuckets: isWeekly,
            TotalAppointments: total,
            CompletedCount: completed,
            CancelledCount: cancelled,
            NoShowCount: noShow,
            CompletionRatePercent: completionRate,
            CancellationRatePercent: cancellationRate,
            NoShowRatePercent: noShowRate,
            CheckInSampleCount: waitSamples.Count,
            AverageWaitMinutes: averageWait,
            LongestWaitMinutes: longestWait,
            VolumeSeries: volumeSeries,
            MaxPeriodCount: maxPeriodCount,
            StatusBreakdown: statusBreakdown,
            HeatmapHours: ClinicHours,
            HeatmapRows: heatmapRows,
            MaxHeatmapCount: maxHeatmap,
            BusiestSlotSummary: busiestSummary,
            DoctorUtilization: utilization,
            FeedbackCount: feedbackCount,
            AverageRating: clinicAverageRating,
            MinRatingFilter: normalizedMinRating,
            DoctorSort: normalizedDoctorSort);
    }

    public string BuildSummaryCsv(ClinicReportData report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();

        // Section 1: Summary KPIs (strictly aggregate metrics, zero patient PII).
        sb.AppendLine("Section,Metric,Value");
        sb.AppendLine($"Summary,Start Date,{CsvField(report.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))}");
        sb.AppendLine($"Summary,End Date,{CsvField(report.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))}");
        sb.AppendLine($"Summary,Time Zone,{CsvField(report.TimeZoneId)}");
        sb.AppendLine($"Summary,Total Appointments,{report.TotalAppointments}");
        sb.AppendLine($"Summary,Completed Appointments,{report.CompletedCount}");
        sb.AppendLine($"Summary,Completion Rate (%),{report.CompletionRatePercent.ToString("0.0", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"Summary,Cancelled Appointments,{report.CancelledCount}");
        sb.AppendLine($"Summary,Cancellation Rate (%),{report.CancellationRatePercent.ToString("0.0", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"Summary,No-Show Appointments,{report.NoShowCount}");
        sb.AppendLine($"Summary,No-Show Rate (%),{report.NoShowRatePercent.ToString("0.0", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"Summary,Check-In Wait Samples,{report.CheckInSampleCount}");
        sb.AppendLine($"Summary,Average Wait (min),{(report.AverageWaitMinutes.HasValue ? report.AverageWaitMinutes.Value.ToString("0.0", CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Summary,Longest Wait (min),{(report.LongestWaitMinutes.HasValue ? report.LongestWaitMinutes.Value.ToString(CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Summary,Feedback Reviews,{report.FeedbackCount}");
        sb.AppendLine($"Summary,Average Rating,{(report.AverageRating.HasValue ? report.AverageRating.Value.ToString("0.0", CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine();

        // Section 2: Appointments per day or week.
        sb.AppendLine(report.IsWeeklyBuckets
            ? "Appointments By Week,Start Date,End Date,Total,Completed,Cancelled,No-Show"
            : "Appointments By Day,Date,End Date,Total,Completed,Cancelled,No-Show");
        foreach (var row in report.VolumeSeries)
        {
            sb.AppendLine(string.Join(",",
                CsvField(row.Label),
                CsvField(row.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                CsvField(row.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                row.TotalCount.ToString(CultureInfo.InvariantCulture),
                row.CompletedCount.ToString(CultureInfo.InvariantCulture),
                row.CancelledCount.ToString(CultureInfo.InvariantCulture),
                row.NoShowCount.ToString(CultureInfo.InvariantCulture)));
        }
        sb.AppendLine();

        // Section 3: Status breakdown.
        sb.AppendLine("Status Breakdown,Count,Share (%)");
        foreach (var row in report.StatusBreakdown)
        {
            sb.AppendLine(string.Join(",",
                CsvField(row.Label),
                row.Count.ToString(CultureInfo.InvariantCulture),
                row.Percent.ToString("0.0", CultureInfo.InvariantCulture)));
        }
        sb.AppendLine();

        // Section 4: Busiest weekday & hour heatmap.
        sb.AppendLine("Weekday & Hour Heatmap," + string.Join(",", report.HeatmapHours.Select(h => $"{h:D2}:00")) + ",Row Total");
        foreach (var row in report.HeatmapRows)
        {
            sb.AppendLine(string.Join(",",
                new[] { CsvField(row.DayLabel) }
                    .Concat(row.Cells.Select(c => c.Count.ToString(CultureInfo.InvariantCulture)))
                    .Append(row.RowTotal.ToString(CultureInfo.InvariantCulture))));
        }
        sb.AppendLine();

        // Section 5: Doctor utilization.
        sb.AppendLine("Doctor Utilization,Specialization,Appointments,Booked Minutes,Scheduled Working Minutes,Utilization (%),Reviews,Average Rating");
        foreach (var row in report.DoctorUtilization)
        {
            sb.AppendLine(string.Join(",",
                CsvField(row.DoctorName),
                CsvField(row.Specialization),
                row.AppointmentCount.ToString(CultureInfo.InvariantCulture),
                row.BookedMinutes.ToString(CultureInfo.InvariantCulture),
                row.ScheduledMinutes.ToString(CultureInfo.InvariantCulture),
                row.UtilizationPercent.ToString("0.0", CultureInfo.InvariantCulture),
                row.ReviewCount.ToString(CultureInfo.InvariantCulture),
                row.AverageRating.HasValue ? row.AverageRating.Value.ToString("0.0", CultureInfo.InvariantCulture) : "N/A"));
        }

        return sb.ToString();
    }

    private static List<PeriodVolumeRow> BuildVolumeSeries(
        DateOnly startDate,
        DateOnly endDate,
        bool isWeekly,
        List<AppointmentMetricRow> appointments)
    {
        var result = new List<PeriodVolumeRow>();

        if (!isWeekly)
        {
            var byDate = appointments
                .GroupBy(a => DateOnly.FromDateTime(a.StartTime))
                .ToDictionary(g => g.Key, g => g.ToList());

            for (var d = startDate; d <= endDate; d = d.AddDays(1))
            {
                byDate.TryGetValue(d, out var dayList);
                dayList ??= [];
                result.Add(new PeriodVolumeRow(
                    StartDate: d,
                    EndDate: d,
                    Label: d.ToString("MMM d", CultureInfo.InvariantCulture),
                    TotalCount: dayList.Count,
                    CompletedCount: dayList.Count(a => a.Status == AppointmentStatus.Completed),
                    CancelledCount: dayList.Count(a => a.Status == AppointmentStatus.Cancelled),
                    NoShowCount: dayList.Count(a => a.Status == AppointmentStatus.NoShow)));
            }

            return result;
        }

        var firstWeekStart = CalendarService.GetWeekStart(startDate);
        var byWeekStart = appointments
            .GroupBy(a => CalendarService.GetWeekStart(DateOnly.FromDateTime(a.StartTime)))
            .ToDictionary(g => g.Key, g => g.ToList());

        for (var wkStart = firstWeekStart; wkStart <= endDate; wkStart = wkStart.AddDays(7))
        {
            var clippedStart = wkStart < startDate ? startDate : wkStart;
            var wkEnd = wkStart.AddDays(6);
            var clippedEnd = wkEnd > endDate ? endDate : wkEnd;

            byWeekStart.TryGetValue(wkStart, out var wkList);
            wkList ??= [];

            result.Add(new PeriodVolumeRow(
                StartDate: clippedStart,
                EndDate: clippedEnd,
                Label: $"{clippedStart.ToString("MMM d", CultureInfo.InvariantCulture)}",
                TotalCount: wkList.Count,
                CompletedCount: wkList.Count(a => a.Status == AppointmentStatus.Completed),
                CancelledCount: wkList.Count(a => a.Status == AppointmentStatus.Cancelled),
                NoShowCount: wkList.Count(a => a.Status == AppointmentStatus.NoShow)));
        }

        return result;
    }

    private static (List<HeatmapRow> Rows, int MaxCount, string? BusiestSummary) BuildHeatmap(
        List<AppointmentMetricRow> appointments)
    {
        var nonCancelled = appointments
            .Where(a => a.Status != AppointmentStatus.Cancelled)
            .ToList();

        var counts = new Dictionary<(DayOfWeek Day, int Hour), int>();
        foreach (var appt in nonCancelled)
        {
            var key = (appt.StartTime.DayOfWeek, appt.StartTime.Hour);
            counts[key] = counts.GetValueOrDefault(key, 0) + 1;
        }

        var maxCount = 0;
        (DayOfWeek Day, int Hour)? peakKey = null;

        foreach (var day in ScheduleService.ClinicDays)
        {
            foreach (var hour in ClinicHours)
            {
                var c = counts.GetValueOrDefault((day, hour), 0);
                if (c > maxCount)
                {
                    maxCount = c;
                    peakKey = (day, hour);
                }
            }
        }

        var rows = new List<HeatmapRow>(ScheduleService.ClinicDays.Length);
        foreach (var day in ScheduleService.ClinicDays)
        {
            var cells = new List<HeatmapCell>(ClinicHours.Length);
            var rowTotal = 0;
            foreach (var hour in ClinicHours)
            {
                var c = counts.GetValueOrDefault((day, hour), 0);
                rowTotal += c;
                var level = ComputeIntensityLevel(c, maxCount);
                cells.Add(new HeatmapCell(day, hour, c, level));
            }

            rows.Add(new HeatmapRow(day, day.ToString()[..3], cells, rowTotal));
        }

        string? busiestSummary = peakKey.HasValue && maxCount > 0
            ? $"{peakKey.Value.Day} at {peakKey.Value.Hour:D2}:00 ({maxCount} {(maxCount == 1 ? "visit" : "visits")})"
            : null;

        return (rows, maxCount, busiestSummary);
    }

    private async Task<List<DoctorUtilizationRow>> BuildDoctorUtilizationAsync(
        DateOnly startDate,
        DateOnly endDate,
        List<AppointmentMetricRow> appointments,
        List<FeedbackMetricRow> feedbackRows,
        int? minRating,
        string doctorSort,
        CancellationToken cancellationToken)
    {
        var appointmentDoctorIds = appointments.Select(a => a.DoctorId).Distinct().ToHashSet();

        var doctors = await db.Doctors
            .AsNoTracking()
            .Where(d => d.IsActive || appointmentDoctorIds.Contains(d.Id))
            .OrderBy(d => d.FullName)
            .ToListAsync(cancellationToken);

        if (doctors.Count == 0)
        {
            return [];
        }

        var doctorIds = doctors.Select(d => d.Id).ToList();

        var holidaysByDate = await db.ClinicHolidays
            .AsNoTracking()
            .Where(h => h.Date >= startDate && h.Date <= endDate)
            .ToDictionaryAsync(h => h.Date, cancellationToken);

        var leaves = await db.DoctorLeaves
            .AsNoTracking()
            .Where(l => doctorIds.Contains(l.DoctorId) && l.StartDate <= endDate && l.EndDate >= startDate)
            .ToListAsync(cancellationToken);

        var schedules = await db.DoctorSchedules
            .AsNoTracking()
            .Where(s => doctorIds.Contains(s.DoctorId))
            .ToListAsync(cancellationToken);

        var leavesByDoctor = leaves
            .GroupBy(l => l.DoctorId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var schedulesByDoctor = schedules
            .GroupBy(s => s.DoctorId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<DoctorSchedule>)g.ToList());

        var nonCancelledByDoctor = appointments
            .Where(a => a.Status != AppointmentStatus.Cancelled)
            .GroupBy(a => a.DoctorId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var feedbackByDoctor = feedbackRows
            .GroupBy(f => f.DoctorId)
            .ToDictionary(
                g => g.Key,
                g => (Count: g.Count(), Average: Math.Round(g.Average(x => (double)x.Rating), 1)));

        var rows = new List<DoctorUtilizationRow>(doctors.Count);
        foreach (var doctor in doctors)
        {
            leavesByDoctor.TryGetValue(doctor.Id, out var docLeaves);
            docLeaves ??= [];

            var docSchedules = schedulesByDoctor.TryGetValue(doctor.Id, out var foundScheds)
                ? foundScheds
                : [];

            var scheduledMinutes = 0;
            for (var d = startDate; d <= endDate; d = d.AddDays(1))
            {
                holidaysByDate.TryGetValue(d, out var holiday);
                var leave = docLeaves.FirstOrDefault(l => l.StartDate <= d && l.EndDate >= d);
                var plan = ScheduleService.EvaluateDayAvailabilityPlan(
                    doctor.FullName,
                    d,
                    holiday,
                    leave,
                    docSchedules);

                if (plan.IsAvailable)
                {
                    foreach (var (winStart, winEnd) in plan.WorkingWindows)
                    {
                        scheduledMinutes += (int)Math.Round((winEnd - winStart).TotalMinutes);
                    }
                }
            }

            nonCancelledByDoctor.TryGetValue(doctor.Id, out var docAppts);
            docAppts ??= [];

            var bookedMinutes = (int)Math.Round(docAppts.Sum(a => Math.Max(0, (a.EndTime - a.StartTime).TotalMinutes)));
            var utilizationPct = scheduledMinutes <= 0
                ? 0m
                : Math.Round(bookedMinutes * 100m / scheduledMinutes, 1);

            feedbackByDoctor.TryGetValue(doctor.Id, out var ratingStats);

            rows.Add(new DoctorUtilizationRow(
                DoctorId: doctor.Id,
                DoctorName: doctor.FullName,
                Specialization: doctor.Specialization,
                IsActive: doctor.IsActive,
                AppointmentCount: docAppts.Count,
                BookedMinutes: bookedMinutes,
                ScheduledMinutes: scheduledMinutes,
                UtilizationPercent: utilizationPct,
                ReviewCount: ratingStats.Count,
                AverageRating: ratingStats.Count > 0 ? ratingStats.Average : null));
        }

        IEnumerable<DoctorUtilizationRow> result = rows;
        if (minRating.HasValue)
        {
            result = result.Where(r => r.AverageRating.HasValue && r.AverageRating.Value >= minRating.Value);
        }

        result = doctorSort switch
        {
            "rating_desc" => result
                .OrderBy(r => r.AverageRating.HasValue ? 0 : 1)
                .ThenByDescending(r => r.AverageRating ?? 0d)
                .ThenByDescending(r => r.ReviewCount)
                .ThenBy(r => r.DoctorName, StringComparer.OrdinalIgnoreCase),
            "rating_asc" => result
                .OrderBy(r => r.AverageRating.HasValue ? 0 : 1)
                .ThenBy(r => r.AverageRating ?? double.MaxValue)
                .ThenByDescending(r => r.ReviewCount)
                .ThenBy(r => r.DoctorName, StringComparer.OrdinalIgnoreCase),
            "utilization_desc" => result
                .OrderByDescending(r => r.UtilizationPercent)
                .ThenBy(r => r.DoctorName, StringComparer.OrdinalIgnoreCase),
            "visits_desc" => result
                .OrderByDescending(r => r.AppointmentCount)
                .ThenBy(r => r.DoctorName, StringComparer.OrdinalIgnoreCase),
            _ => result.OrderBy(r => r.DoctorName, StringComparer.OrdinalIgnoreCase)
        };

        return result.ToList();
    }

    private static decimal ToPercent(int part, int total) =>
        total <= 0 ? 0m : Math.Round(part * 100m / total, 1);

    private static int ComputeIntensityLevel(int count, int maxCount)
    {
        if (count <= 0 || maxCount <= 0)
        {
            return 0;
        }

        var ratio = (double)count / maxCount;
        if (ratio <= 0.25) return 1;
        if (ratio <= 0.50) return 2;
        if (ratio <= 0.75) return 3;
        return 4;
    }

    private static string CsvField(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && (text[0] == '=' || text[0] == '+' || text[0] == '-' || text[0] == '@'))
        {
            text = "'" + text;
        }

        if (text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
        {
            return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        return text;
    }

    private sealed record AppointmentMetricRow(
        int Id,
        int DoctorId,
        DateTime StartTime,
        DateTime EndTime,
        AppointmentStatus Status,
        DateTime? ArrivedAtUtc,
        DateTime? ConsultationStartedAtUtc);

    private sealed record FeedbackMetricRow(int DoctorId, int Rating);
}
