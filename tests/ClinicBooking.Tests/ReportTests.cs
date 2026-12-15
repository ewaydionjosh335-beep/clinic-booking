using System.Text;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Tests;

public class ReportTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _timeProvider;
    private readonly ClinicClock _clock;
    private readonly ScheduleService _scheduleService;
    private readonly ReportService _reportService;

    // 2026-12-15 10:00 Asia/Manila (02:00 UTC), Tuesday.
    private static readonly DateTimeOffset DefaultUtcNow = new(2026, 12, 15, 2, 0, 0, TimeSpan.Zero);

    public ReportTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _timeProvider = new FakeTimeProvider(DefaultUtcNow);
        _clock = ClinicClock.Create(_timeProvider);
        _scheduleService = new ScheduleService(_db, _clock);
        _reportService = new ReportService(_db, _clock);
    }

    [Fact]
    public async Task DefaultDateRange_UsesLast30DaysInManilaTime_AndNormalizesInvertedRange()
    {
        // 2026-12-14 16:30 UTC == 2026-12-15 00:30 Asia/Manila.
        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 14, 16, 30, 0, TimeSpan.Zero));

        var defaultReport = await _reportService.GetReportAsync();
        Assert.Equal(new DateOnly(2026, 11, 16), defaultReport.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 15), defaultReport.EndDate);
        Assert.Equal(30, defaultReport.RangeDays);
        Assert.False(defaultReport.IsWeeklyBuckets);

        var inverted = await _reportService.GetReportAsync(
            from: new DateOnly(2026, 12, 15),
            to: new DateOnly(2026, 12, 10));
        Assert.Equal(new DateOnly(2026, 12, 10), inverted.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 15), inverted.EndDate);
        Assert.Equal(6, inverted.RangeDays);
    }

    [Fact]
    public async Task SummaryMetrics_WaitTimes_StatusBreakdown_AndHeatmap_ComputeAccurately()
    {
        // Clock: 2026-12-15 10:00 Manila (02:00 UTC).
        var mon = new DateOnly(2026, 12, 14);
        var tue = new DateOnly(2026, 12, 15);

        // 2 completed with check-in waits (10 min and 25 min), 1 arrived waiting 40 min, 1 cancelled, 1 no-show.
        _db.Appointments.AddRange(
            MakeAppointment(1, 1, mon, 9, 0, 9, 30, AppointmentStatus.Completed,
                arrivedUtc: new DateTime(2026, 12, 14, 0, 50, 0, DateTimeKind.Utc),
                startedUtc: new DateTime(2026, 12, 14, 1, 0, 0, DateTimeKind.Utc)), // 10 min wait
            MakeAppointment(2, 1, mon, 9, 30, 10, 0, AppointmentStatus.Completed,
                arrivedUtc: new DateTime(2026, 12, 14, 1, 15, 0, DateTimeKind.Utc),
                startedUtc: new DateTime(2026, 12, 14, 1, 40, 0, DateTimeKind.Utc)), // 25 min wait
            MakeAppointment(3, 2, tue, 9, 0, 9, 30, AppointmentStatus.Arrived,
                arrivedUtc: new DateTime(2026, 12, 15, 1, 20, 0, DateTimeKind.Utc)), // 40 min waiting as of 02:00 UTC
            MakeAppointment(4, 2, mon, 9, 0, 9, 30, AppointmentStatus.Cancelled),
            MakeAppointment(5, 3, tue, 14, 0, 14, 30, AppointmentStatus.NoShow),
            // Out of range appointment (excluded)
            MakeAppointment(1, 1, new DateOnly(2026, 10, 1), 9, 0, 9, 30, AppointmentStatus.Completed));
        await _db.SaveChangesAsync();

        var report = await _reportService.GetReportAsync(mon, tue);

        Assert.Equal(5, report.TotalAppointments);
        Assert.Equal(2, report.CompletedCount);
        Assert.Equal(1, report.CancelledCount);
        Assert.Equal(1, report.NoShowCount);
        Assert.Equal(40.0m, report.CompletionRatePercent);
        Assert.Equal(20.0m, report.CancellationRatePercent);
        Assert.Equal(20.0m, report.NoShowRatePercent);

        // Waiting times: (10 + 25 + 40) / 3 = 25.0 avg, 40 longest.
        Assert.Equal(3, report.CheckInSampleCount);
        Assert.Equal(25.0, report.AverageWaitMinutes);
        Assert.Equal(40, report.LongestWaitMinutes);

        // Heatmap counts non-cancelled visits: Monday 09:00 has 2 visits (the cancelled Monday 09:00 is excluded).
        var mondayRow = report.HeatmapRows.Single(r => r.DayOfWeek == DayOfWeek.Monday);
        var mon9 = mondayRow.Cells.Single(c => c.Hour == 9);
        Assert.Equal(2, mon9.Count);
        Assert.Equal(4, mon9.IntensityLevel);
        Assert.Contains("Monday at 09:00", report.BusiestSlotSummary);

        // Status breakdown covers all 7 statuses and sums to 5.
        Assert.Equal(7, report.StatusBreakdown.Count);
        Assert.Equal(5, report.StatusBreakdown.Sum(s => s.Count));
    }

    [Fact]
    public async Task VolumeSeries_SwitchesToWeeklyBucketsWhenSpanExceeds31Days()
    {
        var start = new DateOnly(2026, 10, 1);
        var end = new DateOnly(2026, 12, 15);

        _db.Appointments.AddRange(
            MakeAppointment(1, 1, new DateOnly(2026, 10, 5), 9, 0, 9, 30, AppointmentStatus.Completed),
            MakeAppointment(2, 1, new DateOnly(2026, 11, 10), 10, 0, 10, 30, AppointmentStatus.Confirmed));
        await _db.SaveChangesAsync();

        var report = await _reportService.GetReportAsync(start, end);

        Assert.True(report.IsWeeklyBuckets);
        Assert.Equal(2, report.VolumeSeries.Sum(v => v.TotalCount));
        Assert.Equal(1, report.MaxPeriodCount);
    }

    [Fact]
    public async Task DoctorUtilization_ExcludesBreaksHolidaysLeavesAndCancelledBookings()
    {
        // Doctor 1: Mon-Sat 09:00-17:00 with 12:00-13:00 break -> 420 working min/day.
        var schedule = ScheduleService.ClinicDays.Select(day => new DoctorDayScheduleInput(
            day,
            IsWorkingDay: true,
            StartTime: new TimeOnly(9, 0),
            EndTime: new TimeOnly(17, 0),
            BreakStartTime: new TimeOnly(12, 0),
            BreakEndTime: new TimeOnly(13, 0))).ToList();
        Assert.True((await _scheduleService.SaveDoctorScheduleAsync(1, schedule)).Success);

        var mon = new DateOnly(2026, 12, 14);
        var tue = new DateOnly(2026, 12, 15);
        var wed = new DateOnly(2026, 12, 16);

        // Holiday on Tuesday + Leave for Doctor 1 on Wednesday -> only Monday (420 min) is scheduled working time!
        Assert.True((await _scheduleService.AddClinicHolidayAsync(tue, "Clinic Holiday")).Success);
        Assert.True((await _scheduleService.AddDoctorLeaveAsync(1, wed, wed, "Conference")).Success);

        // Booked on Monday: 60 min (Confirmed) + 45 min (Completed) = 105 min. Cancelled 60 min must be ignored.
        _db.Appointments.AddRange(
            MakeAppointment(1, 1, mon, 9, 0, 10, 0, AppointmentStatus.Confirmed),
            MakeAppointment(2, 1, mon, 10, 0, 10, 45, AppointmentStatus.Completed),
            MakeAppointment(3, 1, mon, 11, 0, 12, 0, AppointmentStatus.Cancelled));
        await _db.SaveChangesAsync();

        var report = await _reportService.GetReportAsync(mon, wed);
        var doc1 = report.DoctorUtilization.Single(d => d.DoctorId == 1);

        Assert.Equal(2, doc1.AppointmentCount);
        Assert.Equal(105, doc1.BookedMinutes);
        Assert.Equal(420, doc1.ScheduledMinutes);
        Assert.Equal(25.0m, doc1.UtilizationPercent);
    }

    [Fact]
    public async Task CsvExport_ContainsSummaryTables_AndExcludesAllPatientPii()
    {
        var mon = new DateOnly(2026, 12, 14);
        var appt = MakeAppointment(1, 1, mon, 9, 0, 9, 30, AppointmentStatus.Completed,
            arrivedUtc: new DateTime(2026, 12, 14, 0, 45, 0, DateTimeKind.Utc),
            startedUtc: new DateTime(2026, 12, 14, 1, 0, 0, DateTimeKind.Utc));
        _db.Appointments.Add(appt);
        await _db.SaveChangesAsync();

        var page = new Pages.Reports.IndexModel(_reportService, _clock)
        {
            From = mon,
            To = mon
        };

        var result = await page.OnGetExportCsvAsync();
        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("text/csv; charset=utf-8", file.ContentType);
        Assert.EndsWith(".csv", file.FileDownloadName);

        var csv = Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("Summary,Total Appointments,1", csv);
        Assert.Contains("Summary,Average Wait (min),15.0", csv);
        Assert.Contains("Status Breakdown,Count,Share (%)", csv);
        Assert.Contains("Weekday & Hour Heatmap,", csv);
        Assert.Contains("Doctor Utilization,Specialization,", csv);
        Assert.Contains("Dr. Clara Reyes", csv);

        // Strictly zero patient names, contact details, or booking references.
        Assert.DoesNotContain("Liam", csv, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Carter", csv, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("liam.carter@example.com", csv, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("555-0101", csv, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(appt.BookingReference, csv, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EmptyDateRange_ReturnsZeroRatesNullWaitTimes_AndEmptyHeatmap()
    {
        var report = await _reportService.GetReportAsync(
            new DateOnly(2026, 1, 5),
            new DateOnly(2026, 1, 10));

        Assert.Equal(0, report.TotalAppointments);
        Assert.Equal(0m, report.CompletionRatePercent);
        Assert.Equal(0m, report.CancellationRatePercent);
        Assert.Equal(0m, report.NoShowRatePercent);
        Assert.Equal(0, report.CheckInSampleCount);
        Assert.Null(report.AverageWaitMinutes);
        Assert.Null(report.LongestWaitMinutes);
        Assert.Equal(0, report.MaxHeatmapCount);
        Assert.Null(report.BusiestSlotSummary);
    }

    private Appointment MakeAppointment(
        int patientId,
        int doctorId,
        DateOnly date,
        int startH,
        int startM,
        int endH,
        int endM,
        AppointmentStatus status,
        DateTime? arrivedUtc = null,
        DateTime? startedUtc = null) =>
        new()
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = patientId,
            DoctorId = doctorId,
            ClinicServiceId = 1,
            StartTime = date.ToDateTime(new TimeOnly(startH, startM)),
            EndTime = date.ToDateTime(new TimeOnly(endH, endM)),
            Reason = "Report test visit",
            Status = status,
            CreatedAt = _clock.UtcNow,
            ArrivedAtUtc = arrivedUtc,
            ConsultationStartedAtUtc = startedUtc
        };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
