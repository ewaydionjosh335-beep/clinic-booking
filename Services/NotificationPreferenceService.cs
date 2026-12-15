using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record NotificationEventDescriptor(
    NotificationEventType EventType,
    string Title,
    string Description,
    bool IsEssential,
    IReadOnlySet<string> ApplicableRoles,
    string? LockReason = null);

public record NotificationPreferenceItem(
    NotificationEventType EventType,
    string Title,
    string Description,
    bool IsEssential,
    string? LockReason,
    bool EmailEnabled,
    bool PushEnabled);

public record NotificationPreferenceUpdate(
    NotificationEventType EventType,
    bool EmailEnabled,
    bool PushEnabled);

public record NotificationPreferenceSaveResult(
    bool Success,
    string? Error = null,
    int SavedCount = 0);

public class NotificationPreferenceService(AppDbContext db, ClinicClock clock)
{
    public const string EssentialLockReason =
        "Essential clinic update — at least one channel must stay enabled.";

    private static readonly IReadOnlyList<NotificationEventDescriptor> Catalog =
    [
        new(
            NotificationEventType.AppointmentConfirmed,
            "Appointment confirmed",
            "Sent when clinic staff confirm your booking or an automatic booking is confirmed.",
            IsEssential: true,
            ApplicableRoles: CreateRoleSet(Roles.Patient),
            LockReason: EssentialLockReason),
        new(
            NotificationEventType.AppointmentDeclined,
            "Appointment declined",
            "Sent when a booking request cannot be confirmed and is declined by the clinic.",
            IsEssential: true,
            ApplicableRoles: CreateRoleSet(Roles.Patient),
            LockReason: EssentialLockReason),
        new(
            NotificationEventType.AppointmentCancelledByClinic,
            "Appointment cancelled by clinic",
            "Sent when clinic staff cancel an upcoming appointment.",
            IsEssential: true,
            ApplicableRoles: CreateRoleSet(Roles.Patient),
            LockReason: EssentialLockReason),
        new(
            NotificationEventType.AppointmentRescheduledByClinic,
            "Appointment rescheduled by clinic",
            "Sent when clinic staff change the date or time of your appointment.",
            IsEssential: true,
            ApplicableRoles: CreateRoleSet(Roles.Patient),
            LockReason: EssentialLockReason),
        new(
            NotificationEventType.GroupSessionCancelled,
            "Group session cancelled",
            "Sent when a scheduled group session is cancelled by the clinic.",
            IsEssential: true,
            ApplicableRoles: CreateRoleSet(Roles.Patient, Roles.Doctor, Roles.Staff, Roles.Admin),
            LockReason: EssentialLockReason),
        new(
            NotificationEventType.AppointmentRequested,
            "Booking request received",
            "Sent when a new pending booking request is submitted.",
            IsEssential: false,
            ApplicableRoles: CreateRoleSet(Roles.Patient, Roles.Staff, Roles.Admin)),
        new(
            NotificationEventType.AppointmentCancelledByPatient,
            "Patient-initiated cancellation",
            "Confirmation or alert when a patient cancels an appointment.",
            IsEssential: false,
            ApplicableRoles: CreateRoleSet(Roles.Patient, Roles.Doctor, Roles.Staff)),
        new(
            NotificationEventType.AppointmentRescheduledByPatient,
            "Patient-initiated reschedule",
            "Confirmation or alert when a patient reschedules an appointment.",
            IsEssential: false,
            ApplicableRoles: CreateRoleSet(Roles.Patient, Roles.Doctor, Roles.Staff)),
        new(
            NotificationEventType.AppointmentReminder,
            "Upcoming appointment reminder",
            "Sent 24 hours before a confirmed appointment.",
            IsEssential: false,
            ApplicableRoles: CreateRoleSet(Roles.Patient)),
        new(
            NotificationEventType.QueueNextInLine,
            "Queue next-in-line alert",
            "Sent when you become next in line in the clinic waiting queue.",
            IsEssential: false,
            ApplicableRoles: CreateRoleSet(Roles.Patient)),
        new(
            NotificationEventType.WaitlistSlotAvailable,
            "Waitlist slot opened",
            "Sent when a matching appointment slot opens on a waitlisted date.",
            IsEssential: false,
            ApplicableRoles: CreateRoleSet(Roles.Patient)),
        new(
            NotificationEventType.FeedbackRequest,
            "Post-visit feedback request",
            "Sent after a visit is completed to invite a rating and optional comment.",
            IsEssential: false,
            ApplicableRoles: CreateRoleSet(Roles.Patient)),
        new(
            NotificationEventType.OnlineVisitLinkReminder,
            "Missing online visit link reminder",
            "Sent 24 hours before a confirmed online visit that does not have a meeting link yet.",
            IsEssential: false,
            ApplicableRoles: CreateRoleSet(Roles.Doctor, Roles.Staff, Roles.Admin))
    ];

    private static readonly Dictionary<NotificationEventType, NotificationEventDescriptor> CatalogByType =
        Catalog.ToDictionary(d => d.EventType);

    private static HashSet<string> CreateRoleSet(params string[] roles) =>
        new(roles, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<NotificationEventDescriptor> GetAllEvents() => Catalog;

    public static IReadOnlyList<NotificationEventDescriptor> GetEventsForRoles(IEnumerable<string> roles)
    {
        var roleSet = new HashSet<string>(
            roles.Where(r => !string.IsNullOrWhiteSpace(r)),
            StringComparer.OrdinalIgnoreCase);

        if (roleSet.Count == 0)
        {
            return [];
        }

        return Catalog
            .Where(d => d.ApplicableRoles.Any(roleSet.Contains))
            .ToList();
    }

    public static bool IsEssential(NotificationEventType eventType) =>
        CatalogByType.TryGetValue(eventType, out var descriptor) && descriptor.IsEssential;

    public async Task<IReadOnlyList<NotificationPreferenceItem>> GetForUserAsync(
        string userId,
        IEnumerable<string> roles,
        CancellationToken cancellationToken = default)
    {
        var applicable = GetEventsForRoles(roles);
        if (string.IsNullOrWhiteSpace(userId) || applicable.Count == 0)
        {
            return applicable
                .Select(d => new NotificationPreferenceItem(
                    d.EventType,
                    d.Title,
                    d.Description,
                    d.IsEssential,
                    d.LockReason,
                    EmailEnabled: true,
                    PushEnabled: true))
                .ToList();
        }

        var saved = await db.UserNotificationPreferences
            .AsNoTracking()
            .Where(p => p.UserId == userId)
            .ToDictionaryAsync(p => p.EventType, cancellationToken);

        return applicable
            .Select(d =>
            {
                if (saved.TryGetValue(d.EventType, out var pref))
                {
                    return new NotificationPreferenceItem(
                        d.EventType,
                        d.Title,
                        d.Description,
                        d.IsEssential,
                        d.LockReason,
                        EmailEnabled: pref.EmailEnabled,
                        PushEnabled: pref.PushEnabled);
                }

                return new NotificationPreferenceItem(
                    d.EventType,
                    d.Title,
                    d.Description,
                    d.IsEssential,
                    d.LockReason,
                    EmailEnabled: true,
                    PushEnabled: true);
            })
            .ToList();
    }

    public async Task<NotificationPreferenceSaveResult> SaveForUserAsync(
        string userId,
        IEnumerable<string> roles,
        IReadOnlyList<NotificationPreferenceUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new NotificationPreferenceSaveResult(false, "User account could not be identified.");
        }

        var applicable = GetEventsForRoles(roles);
        var allowedMap = applicable.ToDictionary(d => d.EventType);

        if (updates.Count == 0)
        {
            return new NotificationPreferenceSaveResult(true, SavedCount: 0);
        }

        // Reject any event type that does not belong to the user's role(s).
        foreach (var update in updates)
        {
            if (!allowedMap.TryGetValue(update.EventType, out var descriptor))
            {
                return new NotificationPreferenceSaveResult(
                    false,
                    "One or more notification events do not apply to your role.");
            }

            if (descriptor.IsEssential && !update.EmailEnabled && !update.PushEnabled)
            {
                return new NotificationPreferenceSaveResult(
                    false,
                    $"'{descriptor.Title}' is an essential notification and cannot have all channels turned off.");
            }
        }

        var existingRows = await db.UserNotificationPreferences
            .Where(p => p.UserId == userId)
            .ToDictionaryAsync(p => p.EventType, cancellationToken);

        var nowUtc = clock.UtcNow;
        var savedCount = 0;

        foreach (var update in updates.GroupBy(u => u.EventType).Select(g => g.Last()))
        {
            if (existingRows.TryGetValue(update.EventType, out var existing))
            {
                existing.EmailEnabled = update.EmailEnabled;
                existing.PushEnabled = update.PushEnabled;
                existing.UpdatedAtUtc = nowUtc;
            }
            else
            {
                db.UserNotificationPreferences.Add(new UserNotificationPreference
                {
                    UserId = userId,
                    EventType = update.EventType,
                    EmailEnabled = update.EmailEnabled,
                    PushEnabled = update.PushEnabled,
                    UpdatedAtUtc = nowUtc
                });
            }

            savedCount++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new NotificationPreferenceSaveResult(true, SavedCount: savedCount);
    }

    public async Task<bool> ShouldSendAsync(
        string? userId,
        NotificationEventType eventType,
        NotificationChannel channel,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return true;
        }

        var pref = await db.UserNotificationPreferences
            .AsNoTracking()
            .FirstOrDefaultAsync(
                p => p.UserId == userId && p.EventType == eventType,
                cancellationToken);

        if (pref is null)
        {
            // Existing users keep default-on behavior until they explicitly change a preference.
            return true;
        }

        if (IsEssential(eventType) && !pref.EmailEnabled && !pref.PushEnabled)
        {
            // Safety guard: essential notifications cannot be muted across all channels.
            return channel == NotificationChannel.Email;
        }

        return channel == NotificationChannel.Email
            ? pref.EmailEnabled
            : pref.PushEnabled;
    }
}
