using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Account;

[Authorize]
public class NotificationsModel(NotificationPreferenceService preferenceService) : PageModel
{
    public IReadOnlyList<NotificationPreferenceItem> Items { get; private set; } = [];
    public string RoleLabel { get; private set; } = Roles.Patient;
    public bool IsPatient { get; private set; }

    [BindProperty]
    public List<PreferenceRowInput> Preferences { get; set; } = [];

    public sealed class PreferenceRowInput
    {
        public NotificationEventType EventType { get; set; }
        public bool EmailEnabled { get; set; }
        public bool PushEnabled { get; set; }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var userId = User.GetUserId();
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var roles = GetCurrentRoles();
        SetRoleContext(roles);

        Items = await preferenceService.GetForUserAsync(userId, roles);
        Preferences = Items
            .Select(i => new PreferenceRowInput
            {
                EventType = i.EventType,
                EmailEnabled = i.EmailEnabled,
                PushEnabled = i.PushEnabled
            })
            .ToList();

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var userId = User.GetUserId();
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var roles = GetCurrentRoles();
        SetRoleContext(roles);

        var updates = (Preferences ?? [])
            .Select(p => new NotificationPreferenceUpdate(p.EventType, p.EmailEnabled, p.PushEnabled))
            .ToList();

        var saveResult = await preferenceService.SaveForUserAsync(userId, roles, updates);
        if (!saveResult.Success)
        {
            ModelState.AddModelError(string.Empty, saveResult.Error ?? "Could not save notification preferences.");
            Items = await preferenceService.GetForUserAsync(userId, roles);

            var postedMap = updates
                .GroupBy(u => u.EventType)
                .ToDictionary(g => g.Key, g => g.Last());

            Preferences = Items
                .Select(i => postedMap.TryGetValue(i.EventType, out var posted)
                    ? new PreferenceRowInput
                    {
                        EventType = i.EventType,
                        EmailEnabled = posted.EmailEnabled,
                        PushEnabled = posted.PushEnabled
                    }
                    : new PreferenceRowInput
                    {
                        EventType = i.EventType,
                        EmailEnabled = i.EmailEnabled,
                        PushEnabled = i.PushEnabled
                    })
                .ToList();

            return Page();
        }

        TempData["StatusMessage"] = "Notification preferences saved.";
        return RedirectToPage();
    }

    private List<string> GetCurrentRoles() =>
        Roles.All.Where(User.IsInRole).ToList();

    private void SetRoleContext(IReadOnlyCollection<string> roles)
    {
        IsPatient = roles.Contains(Roles.Patient, StringComparer.OrdinalIgnoreCase);
        RoleLabel = roles.Count > 0 ? string.Join(", ", roles) : Roles.Patient;
    }
}
