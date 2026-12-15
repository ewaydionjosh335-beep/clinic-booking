using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record DoctorDirectoryQuery(
    string? Name = null,
    string? Specialty = null,
    string? Language = null,
    bool OpeningsNext7Days = false,
    int Page = 1,
    int PageSize = DoctorDirectoryService.DefaultPageSize,
    int? MinRating = null,
    string? SortBy = null);

public record DoctorDirectoryCard(
    Doctor Doctor,
    string Initials,
    IReadOnlyList<string> Languages,
    TimeSlot? NextAvailableSlot,
    bool HasOpeningInNext7Days,
    DoctorRatingSummary RatingSummary);

public record DoctorDirectoryResult(
    IReadOnlyList<DoctorDirectoryCard> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages,
    IReadOnlyList<string> AvailableSpecialties,
    IReadOnlyList<string> AvailableLanguages,
    int NextSlotEvaluatedDoctorCount);

public class DoctorDirectoryService(
    AppDbContext db,
    AvailabilityService availabilityService,
    ClinicClock clock,
    FeedbackService? feedbackService = null)
{
    public const int DefaultPageSize = 9;
    public const int MaxPageSize = 36;
    public const int NextOpeningsWindowDays = 7;

    private readonly FeedbackService _feedbackService = feedbackService ?? new FeedbackService(db, clock);

    public static string NormalizeSortBy(string? sortBy) =>
        sortBy?.Trim().ToLowerInvariant() switch
        {
            "rating_desc" => "rating_desc",
            "rating_asc" => "rating_asc",
            "reviews_desc" => "reviews_desc",
            _ => "name"
        };

    public async Task<DoctorDirectoryResult> SearchAsync(
        DoctorDirectoryQuery query,
        DateTime? now = null)
    {
        var referenceNow = now ?? clock.Now;
        var sevenDayHorizon = referenceNow.AddDays(NextOpeningsWindowDays);

        // Inactive doctors never appear in the directory or filter options.
        var activeDoctors = await db.Doctors
            .AsNoTracking()
            .Where(d => d.IsActive)
            .OrderBy(d => d.FullName)
            .ToListAsync();

        var availableSpecialties = activeDoctors
            .Select(d => d.Specialization.Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var availableLanguages = activeDoctors
            .SelectMany(d => DoctorService.ParseLanguages(d.LanguagesSpoken))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(l => l, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ratingMap = await _feedbackService.GetDoctorRatingSummariesAsync(
            activeDoctors.Select(d => d.Id).ToList());

        DoctorRatingSummary RatingFor(int doctorId) =>
            ratingMap.TryGetValue(doctorId, out var summary) ? summary : DoctorRatingSummary.Empty;

        IEnumerable<Doctor> filtered = activeDoctors;

        if (!string.IsNullOrWhiteSpace(query.Name))
        {
            var term = query.Name.Trim();
            filtered = filtered.Where(d =>
                d.FullName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.Specialty))
        {
            var specialty = query.Specialty.Trim();
            filtered = filtered.Where(d =>
                string.Equals(d.Specialization.Trim(), specialty, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.Language))
        {
            var language = query.Language.Trim();
            filtered = filtered.Where(d =>
                DoctorService.ParseLanguages(d.LanguagesSpoken)
                    .Any(l => string.Equals(l, language, StringComparison.OrdinalIgnoreCase)));
        }

        if (query.MinRating is >= FeedbackService.MinRating and <= FeedbackService.MaxRating)
        {
            var minRating = query.MinRating.Value;
            filtered = filtered.Where(d =>
            {
                var summary = RatingFor(d.Id);
                return !summary.IsNew && summary.AverageRating.HasValue && summary.AverageRating.Value >= minRating;
            });
        }

        var normalizedSort = NormalizeSortBy(query.SortBy);
        var matchedDoctors = ApplySort(filtered, normalizedSort, RatingFor).ToList();
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var requestedPage = Math.Max(1, query.Page);
        var slotDuration = await GetMinimumActiveServiceDurationAsync();

        if (!query.OpeningsNext7Days)
        {
            var totalCount = matchedDoctors.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            var currentPage = Math.Min(requestedPage, totalPages);

            var pageDoctors = matchedDoctors
                .Skip((currentPage - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            var cards = new List<DoctorDirectoryCard>(pageDoctors.Count);
            foreach (var doctor in pageDoctors)
            {
                var nextSlot = await FindNextAvailableSlotAsync(
                    doctor.Id,
                    slotDuration,
                    maxStartTime: null,
                    now: referenceNow);

                var hasOpening7 = nextSlot is not null && nextSlot.Start <= sevenDayHorizon;
                cards.Add(BuildCard(doctor, nextSlot, hasOpening7, RatingFor(doctor.Id)));
            }

            return new DoctorDirectoryResult(
                cards,
                totalCount,
                currentPage,
                pageSize,
                totalPages,
                availableSpecialties,
                availableLanguages,
                NextSlotEvaluatedDoctorCount: pageDoctors.Count);
        }

        // Filter to doctors who have at least one bookable opening within the next 7 days.
        var matchingWithSlots = new List<(Doctor Doctor, TimeSlot NextSlot)>();
        var evaluatedCount = 0;

        foreach (var doctor in matchedDoctors)
        {
            evaluatedCount++;
            var nextSlot = await FindNextAvailableSlotAsync(
                doctor.Id,
                slotDuration,
                maxStartTime: sevenDayHorizon,
                now: referenceNow);

            if (nextSlot is not null && nextSlot.Start <= sevenDayHorizon)
            {
                matchingWithSlots.Add((doctor, nextSlot));
            }
        }

        var openTotalCount = matchingWithSlots.Count;
        var openTotalPages = Math.Max(1, (int)Math.Ceiling(openTotalCount / (double)pageSize));
        var openPage = Math.Min(requestedPage, openTotalPages);

        var openCards = matchingWithSlots
            .Skip((openPage - 1) * pageSize)
            .Take(pageSize)
            .Select(x => BuildCard(x.Doctor, x.NextSlot, hasOpeningInNext7Days: true, RatingFor(x.Doctor.Id)))
            .ToList();

        return new DoctorDirectoryResult(
            openCards,
            openTotalCount,
            openPage,
            pageSize,
            openTotalPages,
            availableSpecialties,
            availableLanguages,
            NextSlotEvaluatedDoctorCount: evaluatedCount);
    }

    public async Task<DoctorDirectoryCard?> GetProfileAsync(
        int doctorId,
        bool includeInactive = false,
        DateTime? now = null)
    {
        var doctor = await db.Doctors
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == doctorId);

        if (doctor is null || (!doctor.IsActive && !includeInactive))
        {
            return null;
        }

        var referenceNow = now ?? clock.Now;
        var sevenDayHorizon = referenceNow.AddDays(NextOpeningsWindowDays);

        TimeSlot? nextSlot = null;
        if (doctor.IsActive)
        {
            var slotDuration = await GetMinimumActiveServiceDurationAsync();
            nextSlot = await FindNextAvailableSlotAsync(
                doctor.Id,
                slotDuration,
                maxStartTime: null,
                now: referenceNow);
        }

        var hasOpening7 = nextSlot is not null && nextSlot.Start <= sevenDayHorizon;
        var ratingSummary = await _feedbackService.GetDoctorRatingSummaryAsync(doctor.Id);
        return BuildCard(doctor, nextSlot, hasOpening7, ratingSummary);
    }

    public async Task<TimeSlot?> FindNextAvailableSlotAsync(
        int doctorId,
        int? durationMinutes = null,
        DateTime? maxStartTime = null,
        DateTime? now = null)
    {
        var referenceNow = now ?? clock.Now;
        var today = DateOnly.FromDateTime(referenceNow);
        var resolvedDuration = durationMinutes ?? await GetMinimumActiveServiceDurationAsync();

        var bookingWindowLimit = today.AddDays(availabilityService.BookingWindowDays);
        var lastDate = bookingWindowLimit;

        if (maxStartTime.HasValue)
        {
            var cutoffDate = DateOnly.FromDateTime(maxStartTime.Value);
            if (cutoffDate < lastDate)
            {
                lastDate = cutoffDate;
            }
        }

        for (var date = today; date <= lastDate; date = date.AddDays(1))
        {
            var result = await availabilityService.GetBookableSlotsAsync(
                doctorId,
                date,
                resolvedDuration,
                patientId: null,
                excludeAppointmentId: null,
                enforceBookingWindow: true,
                now: referenceNow);

            if (!result.IsAvailable || result.Slots.Count == 0)
            {
                continue;
            }

            var firstSlot = result.Slots[0];
            if (maxStartTime.HasValue && firstSlot.Start > maxStartTime.Value)
            {
                return null;
            }

            return firstSlot;
        }

        return null;
    }

    private async Task<int> GetMinimumActiveServiceDurationAsync()
    {
        var minDuration = await db.ClinicServices
            .AsNoTracking()
            .Where(s => s.IsActive)
            .Select(s => (int?)s.DurationMinutes)
            .MinAsync();

        if (!minDuration.HasValue)
        {
            return 30;
        }

        return Math.Clamp(
            minDuration.Value,
            ClinicValidationService.MinDurationMinutes,
            ClinicValidationService.MaxDurationMinutes);
    }

    private static IEnumerable<Doctor> ApplySort(
        IEnumerable<Doctor> doctors,
        string sortBy,
        Func<int, DoctorRatingSummary> ratingFor) =>
        sortBy switch
        {
            "rating_desc" => doctors
                .OrderBy(d => ratingFor(d.Id).IsNew ? 1 : 0)
                .ThenByDescending(d => ratingFor(d.Id).DisplayAverage ?? 0d)
                .ThenByDescending(d => ratingFor(d.Id).ReviewCount)
                .ThenBy(d => d.FullName, StringComparer.OrdinalIgnoreCase),
            "rating_asc" => doctors
                .OrderBy(d => ratingFor(d.Id).IsNew ? 1 : 0)
                .ThenBy(d => ratingFor(d.Id).DisplayAverage ?? double.MaxValue)
                .ThenByDescending(d => ratingFor(d.Id).ReviewCount)
                .ThenBy(d => d.FullName, StringComparer.OrdinalIgnoreCase),
            "reviews_desc" => doctors
                .OrderByDescending(d => ratingFor(d.Id).ReviewCount)
                .ThenByDescending(d => ratingFor(d.Id).AverageRating ?? 0d)
                .ThenBy(d => d.FullName, StringComparer.OrdinalIgnoreCase),
            _ => doctors.OrderBy(d => d.FullName, StringComparer.OrdinalIgnoreCase)
        };

    private static DoctorDirectoryCard BuildCard(
        Doctor doctor,
        TimeSlot? nextAvailableSlot,
        bool hasOpeningInNext7Days,
        DoctorRatingSummary ratingSummary) =>
        new(
            doctor,
            DoctorService.GetInitials(doctor.FullName),
            DoctorService.ParseLanguages(doctor.LanguagesSpoken),
            nextAvailableSlot,
            hasOpeningInNext7Days,
            ratingSummary);
}
