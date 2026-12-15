using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace ClinicBooking.Models;

public class UserNotificationPreference
{
    public int Id { get; set; }

    [Required]
    [StringLength(450)]
    public string UserId { get; set; } = string.Empty;

    public IdentityUser? User { get; set; }

    public NotificationEventType EventType { get; set; }

    public bool EmailEnabled { get; set; } = true;

    public bool PushEnabled { get; set; } = true;

    public DateTime UpdatedAtUtc { get; set; }
}
