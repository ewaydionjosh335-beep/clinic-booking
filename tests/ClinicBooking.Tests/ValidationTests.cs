using ClinicBooking.Services;

namespace ClinicBooking.Tests;

public class ValidationTests
{
    // Fixed reference Monday 2026-12-07 07:00 so tests never depend on wall-clock time.
    private static readonly DateTime RefNow = new(2026, 12, 7, 7, 0, 0);

    [Fact]
    public void ValidateDateOfBirth_AllowsTodayAndPast_RejectsFuture()
    {
        var today = new DateOnly(2026, 12, 11);

        Assert.Null(ClinicValidationService.ValidateDateOfBirth(today, today));
        Assert.Null(ClinicValidationService.ValidateDateOfBirth(today.AddYears(-30), today));
        Assert.NotNull(ClinicValidationService.ValidateDateOfBirth(today.AddDays(1), today));
    }

    [Theory]
    [InlineData(2026, 12, 7, 8, 0, 8, 15)]   // Monday 08:00-08:15 (min duration 15m)
    [InlineData(2026, 12, 12, 15, 0, 17, 0)] // Saturday 15:00-17:00 (max duration 120m, clinic close)
    [InlineData(2026, 12, 9, 10, 30, 11, 0)] // Wednesday 10:30-11:00
    public void ValidateAppointmentTimes_ValidClinicHourSlots_ReturnNoErrors(
        int year, int month, int day, int startHour, int startMin, int endHour, int endMin)
    {
        var start = new DateTime(year, month, day, startHour, startMin, 0);
        var end = new DateTime(year, month, day, endHour, endMin, 0);

        var errors = ClinicValidationService.ValidateAppointmentTimes(start, end, requireFuture: true, now: RefNow);

        Assert.Empty(errors);
    }

    [Fact]
    public void ValidateAppointmentTimes_PastStartTime_RejectedWhenRequireFuture()
    {
        var start = new DateTime(2026, 12, 5, 9, 0, 0); // Saturday before RefNow
        var end = new DateTime(2026, 12, 5, 9, 30, 0);

        var requiredFutureErrors = ClinicValidationService.ValidateAppointmentTimes(start, end, requireFuture: true, now: RefNow);
        var unchangedTimeErrors = ClinicValidationService.ValidateAppointmentTimes(start, end, requireFuture: false, now: RefNow);

        Assert.Contains(requiredFutureErrors, e => e.Contains("in the future"));
        Assert.Empty(unchangedTimeErrors);
    }

    [Theory]
    [InlineData(10, 0, 10, 0)]  // Equal
    [InlineData(10, 30, 10, 0)] // End before start
    public void ValidateAppointmentTimes_EndNotAfterStart_ReturnsError(int startHour, int startMin, int endHour, int endMin)
    {
        var start = new DateTime(2026, 12, 8, startHour, startMin, 0);
        var end = new DateTime(2026, 12, 8, endHour, endMin, 0);

        var errors = ClinicValidationService.ValidateAppointmentTimes(start, end, requireFuture: true, now: RefNow);

        Assert.Contains(errors, e => e.Contains("End time must be after start time"));
    }

    [Theory]
    [InlineData(9, 0, 9, 14)]  // 14 minutes (< 15)
    [InlineData(9, 0, 11, 1)]  // 121 minutes (> 120)
    public void ValidateAppointmentTimes_OutOfRangeDuration_ReturnsError(int startHour, int startMin, int endHour, int endMin)
    {
        var start = new DateTime(2026, 12, 8, startHour, startMin, 0);
        var end = new DateTime(2026, 12, 8, endHour, endMin, 0);

        var errors = ClinicValidationService.ValidateAppointmentTimes(start, end, requireFuture: true, now: RefNow);

        Assert.Contains(errors, e => e.Contains("15 and 120 minutes"));
    }

    [Theory]
    [InlineData(2026, 12, 13, 10, 0, 10, 30)] // Sunday
    [InlineData(2026, 12, 8, 7, 59, 8, 30)]   // Before 8:00 AM
    [InlineData(2026, 12, 8, 16, 30, 17, 1)]  // After 5:00 PM
    public void ValidateAppointmentTimes_OutsideClinicHours_ReturnsError(
        int year, int month, int day, int startHour, int startMin, int endHour, int endMin)
    {
        var start = new DateTime(year, month, day, startHour, startMin, 0);
        var end = new DateTime(year, month, day, endHour, endMin, 0);

        var errors = ClinicValidationService.ValidateAppointmentTimes(start, end, requireFuture: true, now: RefNow);

        Assert.Contains(errors, e => e.Contains("Monday to Saturday, 8:00 AM to 5:00 PM"));
    }

    [Fact]
    public void ValidateAppointmentTimes_SpanningMidnight_ReturnsClinicHoursError()
    {
        var start = new DateTime(2026, 12, 8, 23, 30, 0);
        var end = new DateTime(2026, 12, 9, 0, 15, 0);

        var errors = ClinicValidationService.ValidateAppointmentTimes(start, end, requireFuture: true, now: RefNow);

        Assert.Contains(errors, e => e.Contains("Monday to Saturday, 8:00 AM to 5:00 PM"));
    }
}
