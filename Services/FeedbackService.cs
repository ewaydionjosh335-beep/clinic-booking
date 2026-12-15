using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record DoctorRatingSummary(int ReviewCount, double? AverageRating)
{
    public static readonly DoctorRatingSummary Empty = new(0, null);

    public bool IsNew => ReviewCount < FeedbackService.MinimumReviewsForAverage;
    public double? DisplayAverage => IsNew ? null : AverageRating;
}

public record PublicDoctorReview(
    int Id,
    int Rating,
    string Comment,
    DateTime CreatedAtUtc);

public record DoctorDashboardFeedbackItem(
    int Id,
    int Rating,
    string? VisibleComment,
    bool IsHidden,
    DateTime CreatedAtUtc,
    DateTime VisitStartTime,
    string? ServiceName);

public record FeedbackEligibility(
    bool CanSubmit,
    bool AlreadySubmitted,
    bool WindowExpired,
    string? Reason,
    DateTime? DeadlineClinicTime,
    AppointmentFeedback? ExistingFeedback);

public record FeedbackOperationResult(
    bool Success,
    bool Forbidden = false,
    string? Error = null,
    AppointmentFeedback? Feedback = null);

public class FeedbackService(AppDbContext db, ClinicClock clock)
{
    public const int MinRating = 1;
    public const int MaxRating = 5;
    public const int MaxCommentLength = 500;
    public const int MaxModerationReasonLength = 500;
    public const int FeedbackWindowDays = 14;
    public const int MinimumReviewsForAverage = 3;

    public static bool IsFeedbackOwner(Appointment appointment, string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId) || appointment.Patient is null)
        {
            return false;
        }

        return string.Equals(appointment.Patient.UserId, userId, StringComparison.Ordinal) ||
               string.Equals(appointment.Patient.GuardianUserId, userId, StringComparison.Ordinal);
    }

    public DateTime GetCompletionClinicTime(Appointment appointment)
    {
        if (appointment.CompletedAtUtc.HasValue)
        {
            return clock.ToClinicTime(
                new DateTimeOffset(DateTime.SpecifyKind(appointment.CompletedAtUtc.Value, DateTimeKind.Utc)));
        }

        var completedHistory = appointment.StatusHistory
            .Where(h => h.ToStatus == AppointmentStatus.Completed)
            .OrderByDescending(h => h.ChangedAtUtc)
            .FirstOrDefault();

        if (completedHistory is not null)
        {
            return clock.ToClinicTime(
                new DateTimeOffset(DateTime.SpecifyKind(completedHistory.ChangedAtUtc, DateTimeKind.Utc)));
        }

        return appointment.EndTime;
    }

    public async Task<FeedbackEligibility> GetEligibilityAsync(
        int appointmentId,
        string? userId,
        DateTime? now = null)
    {
        var appointment = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
            .Include(a => a.StatusHistory)
            .Include(a => a.Feedback)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment is null || !IsFeedbackOwner(appointment, userId))
        {
            return new FeedbackEligibility(
                CanSubmit: false,
                AlreadySubmitted: false,
                WindowExpired: false,
                Reason: null,
                DeadlineClinicTime: null,
                ExistingFeedback: null);
        }

        if (appointment.Feedback is not null)
        {
            return new FeedbackEligibility(
                CanSubmit: false,
                AlreadySubmitted: true,
                WindowExpired: false,
                Reason: null,
                DeadlineClinicTime: null,
                ExistingFeedback: appointment.Feedback);
        }

        if (appointment.Status != AppointmentStatus.Completed)
        {
            return new FeedbackEligibility(
                CanSubmit: false,
                AlreadySubmitted: false,
                WindowExpired: false,
                Reason: "Feedback can only be submitted after the visit is completed.",
                DeadlineClinicTime: null,
                ExistingFeedback: null);
        }

        var deadline = GetCompletionClinicTime(appointment).AddDays(FeedbackWindowDays);
        var referenceNow = now ?? clock.Now;
        if (referenceNow > deadline)
        {
            return new FeedbackEligibility(
                CanSubmit: false,
                AlreadySubmitted: false,
                WindowExpired: true,
                Reason: $"The {FeedbackWindowDays}-day feedback window for this visit has closed.",
                DeadlineClinicTime: deadline,
                ExistingFeedback: null);
        }

        return new FeedbackEligibility(
            CanSubmit: true,
            AlreadySubmitted: false,
            WindowExpired: false,
            Reason: null,
            DeadlineClinicTime: deadline,
            ExistingFeedback: null);
    }

    public async Task<FeedbackOperationResult> SubmitAsync(
        int appointmentId,
        string? userId,
        int rating,
        string? comment,
        DateTime? now = null)
    {
        var appointment = await db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.StatusHistory)
            .Include(a => a.Feedback)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment is null)
        {
            return new FeedbackOperationResult(false, Error: "Appointment not found.");
        }

        if (!IsFeedbackOwner(appointment, userId))
        {
            return new FeedbackOperationResult(
                false,
                Forbidden: true,
                Error: "Only the patient or guardian account for this appointment can leave feedback.");
        }

        if (appointment.Status != AppointmentStatus.Completed)
        {
            return new FeedbackOperationResult(
                false,
                Error: "Feedback can only be submitted after the appointment is completed.");
        }

        if (appointment.Feedback is not null ||
            await db.AppointmentFeedbacks.AnyAsync(f => f.AppointmentId == appointmentId))
        {
            return new FeedbackOperationResult(
                false,
                Error: "Feedback has already been submitted for this appointment.");
        }

        var deadline = GetCompletionClinicTime(appointment).AddDays(FeedbackWindowDays);
        var referenceNow = now ?? clock.Now;
        if (referenceNow > deadline)
        {
            return new FeedbackOperationResult(
                false,
                Error: $"Feedback can only be submitted within {FeedbackWindowDays} days after a visit is completed.");
        }

        if (rating < MinRating || rating > MaxRating)
        {
            return new FeedbackOperationResult(
                false,
                Error: $"Please choose a rating between {MinRating} and {MaxRating} stars.");
        }

        var trimmedComment = comment?.Trim();
        var normalizedComment = string.IsNullOrWhiteSpace(trimmedComment) ? null : trimmedComment;
        if (normalizedComment is not null && normalizedComment.Length > MaxCommentLength)
        {
            return new FeedbackOperationResult(
                false,
                Error: $"Comment cannot exceed {MaxCommentLength} characters.");
        }

        var feedback = new AppointmentFeedback
        {
            AppointmentId = appointment.Id,
            DoctorId = appointment.DoctorId,
            PatientId = appointment.PatientId,
            Rating = rating,
            Comment = normalizedComment,
            SubmittedByUserId = userId!,
            CreatedAtUtc = clock.UtcNow,
            IsHidden = false
        };

        db.AppointmentFeedbacks.Add(feedback);
        try
        {
            await db.SaveChangesAsync();
            return new FeedbackOperationResult(true, Feedback: feedback);
        }
        catch (DbUpdateException)
        {
            // Guard against concurrent double submissions on the unique AppointmentId index.
            return new FeedbackOperationResult(
                false,
                Error: "Feedback has already been submitted for this appointment.");
        }
    }

    public async Task<DoctorRatingSummary> GetDoctorRatingSummaryAsync(int doctorId)
    {
        var map = await GetDoctorRatingSummariesAsync([doctorId]);
        return map.TryGetValue(doctorId, out var summary) ? summary : DoctorRatingSummary.Empty;
    }

    public async Task<Dictionary<int, DoctorRatingSummary>> GetDoctorRatingSummariesAsync(
        IReadOnlyCollection<int> doctorIds)
    {
        if (doctorIds.Count == 0)
        {
            return [];
        }

        var aggregates = await db.AppointmentFeedbacks
            .AsNoTracking()
            .Where(f => doctorIds.Contains(f.DoctorId))
            .GroupBy(f => f.DoctorId)
            .Select(g => new
            {
                DoctorId = g.Key,
                Count = g.Count(),
                Average = g.Average(f => (double)f.Rating)
            })
            .ToListAsync();

        var result = new Dictionary<int, DoctorRatingSummary>(doctorIds.Count);
        foreach (var agg in aggregates)
        {
            result[agg.DoctorId] = new DoctorRatingSummary(agg.Count, Math.Round(agg.Average, 1));
        }

        return result;
    }

    public async Task<List<PublicDoctorReview>> GetRecentVisibleCommentsForDoctorAsync(
        int doctorId,
        int take = 10)
    {
        var limit = Math.Clamp(take, 1, 50);

        return await db.AppointmentFeedbacks
            .AsNoTracking()
            .Where(f =>
                f.DoctorId == doctorId &&
                !f.IsHidden &&
                f.Comment != null &&
                f.Comment != "")
            .OrderByDescending(f => f.CreatedAtUtc)
            .Take(limit)
            .Select(f => new PublicDoctorReview(
                f.Id,
                f.Rating,
                f.Comment!,
                f.CreatedAtUtc))
            .ToListAsync();
    }

    public async Task<List<DoctorDashboardFeedbackItem>> GetDoctorDashboardFeedbackAsync(
        int doctorId,
        int take = 20)
    {
        var limit = Math.Clamp(take, 1, 50);

        var rows = await db.AppointmentFeedbacks
            .AsNoTracking()
            .Include(f => f.Appointment)
                .ThenInclude(a => a!.ClinicService)
            .Where(f => f.DoctorId == doctorId)
            .OrderByDescending(f => f.CreatedAtUtc)
            .Take(limit)
            .ToListAsync();

        return rows
            .Select(f => new DoctorDashboardFeedbackItem(
                f.Id,
                f.Rating,
                f.IsHidden ? null : f.Comment,
                f.IsHidden,
                f.CreatedAtUtc,
                f.Appointment?.StartTime ?? f.CreatedAtUtc,
                f.Appointment?.ClinicService?.Name))
            .ToList();
    }

    public async Task<HashSet<int>> GetEligibleAppointmentIdsAsync(
        IReadOnlyCollection<int> appointmentIds,
        string? userId,
        DateTime? now = null)
    {
        if (appointmentIds.Count == 0 || string.IsNullOrWhiteSpace(userId))
        {
            return [];
        }

        var referenceNow = now ?? clock.Now;
        var completed = await db.Appointments
            .AsNoTracking()
            .Include(a => a.Patient)
            .Include(a => a.StatusHistory)
            .Include(a => a.Feedback)
            .Where(a =>
                appointmentIds.Contains(a.Id) &&
                a.Status == AppointmentStatus.Completed &&
                a.Feedback == null)
            .ToListAsync();

        var eligible = new HashSet<int>();
        foreach (var appt in completed)
        {
            if (!IsFeedbackOwner(appt, userId))
            {
                continue;
            }

            var deadline = GetCompletionClinicTime(appt).AddDays(FeedbackWindowDays);
            if (referenceNow <= deadline)
            {
                eligible.Add(appt.Id);
            }
        }

        return eligible;
    }

    public async Task<List<AppointmentFeedback>> GetAllForAdminAsync(
        int? doctorId = null,
        int? rating = null,
        string? visibility = null)
    {
        var query = db.AppointmentFeedbacks
            .AsNoTracking()
            .Include(f => f.Doctor)
            .Include(f => f.Patient)
            .Include(f => f.Appointment)
                .ThenInclude(a => a!.ClinicService)
            .Include(f => f.ModerationHistory.OrderByDescending(m => m.ChangedAtUtc))
            .AsQueryable();

        if (doctorId.HasValue && doctorId.Value > 0)
        {
            query = query.Where(f => f.DoctorId == doctorId.Value);
        }

        if (rating is >= MinRating and <= MaxRating)
        {
            query = query.Where(f => f.Rating == rating.Value);
        }

        if (string.Equals(visibility, "visible", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(f => !f.IsHidden);
        }
        else if (string.Equals(visibility, "hidden", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(f => f.IsHidden);
        }

        return await query
            .OrderByDescending(f => f.CreatedAtUtc)
            .ToListAsync();
    }

    public async Task<FeedbackOperationResult> SetCommentHiddenAsync(
        int feedbackId,
        bool hide,
        string? reason,
        string? actor)
    {
        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            return new FeedbackOperationResult(
                false,
                Error: "Please provide a moderation reason.");
        }

        if (trimmedReason.Length > MaxModerationReasonLength)
        {
            return new FeedbackOperationResult(
                false,
                Error: $"Moderation reason cannot exceed {MaxModerationReasonLength} characters.");
        }

        var feedback = await db.AppointmentFeedbacks.FirstOrDefaultAsync(f => f.Id == feedbackId);
        if (feedback is null)
        {
            return new FeedbackOperationResult(false, Error: "Feedback entry not found.");
        }

        if (feedback.IsHidden == hide)
        {
            return new FeedbackOperationResult(
                false,
                Error: hide ? "This comment is already hidden." : "This comment is already visible.");
        }

        var utcNow = clock.UtcNow;
        var normalizedActor = string.IsNullOrWhiteSpace(actor) ? Roles.Admin : actor.Trim();

        feedback.IsHidden = hide;
        feedback.ModerationReason = trimmedReason;
        feedback.ModeratedBy = normalizedActor;
        feedback.ModeratedAtUtc = utcNow;

        db.FeedbackModerationLogs.Add(new FeedbackModerationLog
        {
            FeedbackId = feedback.Id,
            Action = hide ? "Hidden" : "Unhidden",
            Reason = trimmedReason,
            ChangedBy = normalizedActor,
            ChangedAtUtc = utcNow
        });

        await db.SaveChangesAsync();
        return new FeedbackOperationResult(true, Feedback: feedback);
    }
}
