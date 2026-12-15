using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize]
public class ProfileModel(
    DoctorDirectoryService directoryService,
    ScheduleService scheduleService,
    FeedbackService? feedbackService = null,
    ClinicClock? clock = null) : PageModel
{
    public DoctorDirectoryCard Card { get; private set; } = null!;
    public bool HasCustomSchedule { get; private set; }
    public List<DoctorSchedule> WeeklySchedule { get; private set; } = [];
    public List<PublicDoctorReview> RecentReviews { get; private set; } = [];
    public bool CanBook { get; private set; }
    public bool CanEditFullProfile { get; private set; }
    public bool CanEditOwnProfile { get; private set; }

    public DateTime ToClinicTime(DateTime utcTime) =>
        clock is null
            ? utcTime
            : clock.ToClinicTime(new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)));

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var includeInactive = User.IsStaffOrAdmin();
        var card = await directoryService.GetProfileAsync(id, includeInactive: includeInactive);
        if (card is null)
        {
            return NotFound();
        }

        Card = card;
        HasCustomSchedule = await scheduleService.HasCustomScheduleAsync(id);
        WeeklySchedule = await scheduleService.GetDoctorWeeklyScheduleAsync(id);
        RecentReviews = feedbackService is null
            ? []
            : await feedbackService.GetRecentVisibleCommentsForDoctorAsync(id);

        CanBook = card.Doctor.IsActive && !User.IsDoctor();
        CanEditFullProfile = User.IsInRole(Roles.Admin);
        CanEditOwnProfile = User.IsDoctor() &&
            !string.IsNullOrWhiteSpace(card.Doctor.UserId) &&
            string.Equals(card.Doctor.UserId, User.GetUserId(), StringComparison.Ordinal);

        return Page();
    }
}
