using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record ServiceRuleEvaluation(
    bool IsAllowed,
    string? Error = null,
    bool CanStaffOverride = false,
    IReadOnlyList<string>? OverriddenRules = null);

public class ServiceBookingRuleService(AppDbContext db, ClinicClock clock)
{
    public const int MaxOverrideReasonLength = 500;

    public static int GetEffectiveMinimumNoticeMinutes(ClinicService service, int globalMinimumNoticeMinutes) =>
        Math.Max(0, service.MinimumNoticeMinutesOverride ?? globalMinimumNoticeMinutes);

    public static int GetEffectiveMaxAdvanceDays(ClinicService service, int globalBookingWindowDays) =>
        Math.Max(1, service.MaxAdvanceDaysOverride ?? globalBookingWindowDays);

    public async Task<ServiceRuleEvaluation> EvaluateAsync(
        ClinicService service,
        int doctorId,
        int? patientId,
        bool isPatientActor,
        DateTime? startTime = null,
        int globalMinimumNoticeMinutes = 120,
        int globalBookingWindowDays = 60,
        DateTime? now = null,
        string? staffOverrideReason = null,
        int? excludeAppointmentId = null)
    {
        var trimmedOverride = isPatientActor ? null : staffOverrideReason?.Trim();
        if (!string.IsNullOrEmpty(trimmedOverride) && trimmedOverride.Length > MaxOverrideReasonLength)
        {
            return new ServiceRuleEvaluation(
                false,
                $"Rule override reason cannot exceed {MaxOverrideReasonLength} characters.");
        }

        var hasStaffOverride = !isPatientActor && !string.IsNullOrWhiteSpace(trimmedOverride);
        var overriddenRules = new List<string>();

        // 1. Patient self-booking rule (never overridable by patient; staff/admin can always book).
        if (isPatientActor && !service.AllowPatientSelfBooking)
        {
            return new ServiceRuleEvaluation(
                false,
                $"{service.Name} can only be booked by clinic staff. Please contact the clinic to schedule.");
        }

        // 2. Allowed doctors rule (none selected means all doctors offer it; not overridable).
        var allowedDoctorIds = service.ServiceDoctors.Count > 0
            ? service.ServiceDoctors.Select(sd => sd.DoctorId).ToHashSet()
            : (await db.ClinicServiceDoctors
                .AsNoTracking()
                .Where(sd => sd.ClinicServiceId == service.Id)
                .Select(sd => sd.DoctorId)
                .ToListAsync())
                .ToHashSet();

        if (allowedDoctorIds.Count > 0 && !allowedDoctorIds.Contains(doctorId))
        {
            return new ServiceRuleEvaluation(
                false,
                $"The selected doctor does not offer {service.Name}. Please choose another doctor.");
        }

        // 3. Active bookings limit per patient for this service (not overridable).
        if (patientId.HasValue && service.MaxActiveBookingsPerPatient.HasValue)
        {
            var limit = service.MaxActiveBookingsPerPatient.Value;
            var activeCount = await db.Appointments
                .AsNoTracking()
                .CountAsync(a =>
                    a.PatientId == patientId.Value &&
                    a.ClinicServiceId == service.Id &&
                    (!excludeAppointmentId.HasValue || a.Id != excludeAppointmentId.Value) &&
                    a.Status != AppointmentStatus.Completed &&
                    a.Status != AppointmentStatus.Cancelled &&
                    a.Status != AppointmentStatus.NoShow);

            if (activeCount >= limit)
            {
                var subject = isPatientActor ? "You already have" : "This patient already has";
                var bookingWord = limit == 1 ? "booking" : "bookings";
                return new ServiceRuleEvaluation(
                    false,
                    $"{subject} the maximum of {limit} active {bookingWord} for {service.Name}.");
            }
        }

        // 4. Audience rule (checked per patient record so dependents are evaluated independently).
        if (patientId.HasValue && service.Audience != ServiceAudience.Anyone)
        {
            var isReturning = await db.Appointments
                .AsNoTracking()
                .AnyAsync(a =>
                    a.PatientId == patientId.Value &&
                    a.Status == AppointmentStatus.Completed);

            string? audienceError = null;
            if (service.Audience == ServiceAudience.NewPatientsOnly && isReturning)
            {
                audienceError = $"{service.Name} is available for new patients only.";
            }
            else if (service.Audience == ServiceAudience.ReturningPatientsOnly && !isReturning)
            {
                audienceError = $"{service.Name} is available for returning patients only (at least one completed clinic visit is required).";
            }

            if (audienceError is not null)
            {
                if (hasStaffOverride)
                {
                    overriddenRules.Add("audience");
                }
                else
                {
                    var message = isPatientActor
                        ? audienceError
                        : $"{audienceError} Enter a rule override reason to book anyway.";
                    return new ServiceRuleEvaluation(false, message, CanStaffOverride: !isPatientActor);
                }
            }
        }

        // 5. Minimum notice and maximum advance days rules (when a start time is provided).
        if (startTime.HasValue)
        {
            var referenceNow = now ?? clock.Now;
            var today = DateOnly.FromDateTime(referenceNow);

            var enforceNotice = isPatientActor || service.MinimumNoticeMinutesOverride.HasValue;
            if (enforceNotice)
            {
                var effectiveNotice = GetEffectiveMinimumNoticeMinutes(service, globalMinimumNoticeMinutes);
                var minStart = referenceNow.AddMinutes(effectiveNotice);
                if (startTime.Value < minStart)
                {
                    var noticeError = effectiveNotice > 0
                        ? $"Appointments for {service.Name} must be booked at least {AvailabilityService.FormatNoticeDuration(effectiveNotice)} in advance."
                        : "Appointment start time must be in the future.";

                    if (hasStaffOverride)
                    {
                        overriddenRules.Add("notice");
                    }
                    else
                    {
                        var message = isPatientActor
                            ? noticeError
                            : $"{noticeError} Enter a rule override reason to book anyway.";
                        return new ServiceRuleEvaluation(false, message, CanStaffOverride: !isPatientActor);
                    }
                }
            }

            var enforceMaxAdvance = isPatientActor || service.MaxAdvanceDaysOverride.HasValue;
            if (enforceMaxAdvance)
            {
                var effectiveMaxDays = GetEffectiveMaxAdvanceDays(service, globalBookingWindowDays);
                var maxDate = today.AddDays(effectiveMaxDays);
                if (DateOnly.FromDateTime(startTime.Value) > maxDate)
                {
                    var advanceError =
                        $"Appointments for {service.Name} can only be booked up to {effectiveMaxDays} days in advance (through {maxDate:yyyy-MM-dd}).";

                    if (hasStaffOverride)
                    {
                        overriddenRules.Add("notice");
                    }
                    else
                    {
                        var message = isPatientActor
                            ? advanceError
                            : $"{advanceError} Enter a rule override reason to book anyway.";
                        return new ServiceRuleEvaluation(false, message, CanStaffOverride: !isPatientActor);
                    }
                }
            }
        }

        return new ServiceRuleEvaluation(
            true,
            OverriddenRules: overriddenRules.Count > 0 ? overriddenRules.Distinct(StringComparer.Ordinal).ToList() : null);
    }
}
