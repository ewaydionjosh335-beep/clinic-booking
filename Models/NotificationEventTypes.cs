namespace ClinicBooking.Models;

/// <summary>
/// Shared catalog of named notification event types across V4-V7 so notification
/// routing and per-user preferences (G7) operate on a single source of truth.
/// </summary>
public enum NotificationEventType
{
    AppointmentRequested = 1,
    AppointmentConfirmed = 2,
    AppointmentDeclined = 3,
    AppointmentCancelledByClinic = 4,
    AppointmentCancelledByPatient = 5,
    AppointmentRescheduledByClinic = 6,
    AppointmentRescheduledByPatient = 7,
    AppointmentReminder = 8,
    QueueNextInLine = 9,
    WaitlistSlotAvailable = 10,
    FeedbackRequest = 11,
    GroupSessionCancelled = 12,
    OnlineVisitLinkReminder = 13
}

public enum NotificationChannel
{
    Email = 1,
    Push = 2
}
