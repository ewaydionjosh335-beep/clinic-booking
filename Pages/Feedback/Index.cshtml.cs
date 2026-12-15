using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Feedback;

[Authorize(Roles = Roles.Admin)]
public class IndexModel(
    FeedbackService feedbackService,
    DoctorService doctorService,
    ClinicClock clock) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public int? DoctorId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? Rating { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Visibility { get; set; }

    [BindProperty]
    public string ModerationReason { get; set; } = string.Empty;

    public List<AppointmentFeedback> FeedbackItems { get; private set; } = [];
    public List<Doctor> Doctors { get; private set; } = [];
    public int HiddenCount { get; private set; }
    public double? AverageRating { get; private set; }
    public string ClinicTimeZoneId => clock.TimeZoneId;

    public bool HasActiveFilters =>
        (DoctorId.HasValue && DoctorId.Value > 0) ||
        Rating.HasValue ||
        !string.IsNullOrWhiteSpace(Visibility);

    public DateTime ToClinicTime(DateTime utcTime) =>
        clock.ToClinicTime(new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)));

    public async Task OnGetAsync()
    {
        Doctors = await doctorService.GetAllAsync();
        FeedbackItems = await feedbackService.GetAllForAdminAsync(DoctorId, Rating, Visibility);
        HiddenCount = FeedbackItems.Count(f => f.IsHidden);
        AverageRating = FeedbackItems.Count > 0
            ? Math.Round(FeedbackItems.Average(f => (double)f.Rating), 1)
            : null;
    }

    public Task<IActionResult> OnPostHideAsync(int id) =>
        ModerateAsync(id, hide: true);

    public Task<IActionResult> OnPostUnhideAsync(int id) =>
        ModerateAsync(id, hide: false);

    private async Task<IActionResult> ModerateAsync(int id, bool hide)
    {
        var result = await feedbackService.SetCommentHiddenAsync(
            id,
            hide,
            ModerationReason,
            actor: User.GetActorLabel());

        TempData[result.Success ? "StatusMessage" : "ErrorMessage"] = result.Success
            ? (hide ? "Comment hidden from public view and moderation recorded." : "Comment restored to public view and moderation recorded.")
            : result.Error;

        return RedirectToPage("./Index", new { DoctorId, Rating, Visibility });
    }
}
