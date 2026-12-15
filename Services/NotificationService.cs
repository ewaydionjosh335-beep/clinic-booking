using ClinicBooking.Models;

namespace ClinicBooking.Services;

public record NotificationSendResult(
    bool Sent,
    bool SkippedByPreference = false,
    string? Error = null);

/// <summary>
/// Centralized notification delivery service keyed by <see cref="NotificationEventType"/>.
/// Notification failures are logged and returned in <see cref="NotificationSendResult"/>
/// rather than throwing, so delivery issues never block triggering clinic actions.
/// </summary>
public class NotificationService(
    IEmailService emailService,
    ILogger<NotificationService> logger,
    NotificationPreferenceService? preferenceService = null)
{
    public Task<bool> ShouldSendAsync(
        NotificationEventType eventType,
        string? recipientUserId,
        NotificationChannel channel,
        CancellationToken cancellationToken = default) =>
        preferenceService is null
            ? Task.FromResult(true)
            : preferenceService.ShouldSendAsync(recipientUserId, eventType, channel, cancellationToken);

    public async Task<NotificationSendResult> SendEmailAsync(
        NotificationEventType eventType,
        string? recipientUserId,
        string toEmail,
        string toName,
        string subject,
        string body,
        CancellationToken cancellationToken = default)
    {
        if (preferenceService is not null)
        {
            var allowed = await preferenceService.ShouldSendAsync(
                recipientUserId,
                eventType,
                NotificationChannel.Email,
                cancellationToken);

            if (!allowed)
            {
                logger.LogDebug(
                    "Skipped {EventType} email notification for user {UserId}: disabled by user preference.",
                    eventType,
                    recipientUserId ?? "(none)");
                return new NotificationSendResult(Sent: false, SkippedByPreference: true);
            }
        }

        if (string.IsNullOrWhiteSpace(toEmail))
        {
            logger.LogWarning(
                "Skipped {EventType} notification for user {UserId}: recipient email is empty.",
                eventType,
                recipientUserId ?? "(none)");
            return new NotificationSendResult(false, Error: "Recipient email is missing.");
        }

        try
        {
            await emailService.SendAsync(toEmail, toName, subject, body, cancellationToken);
            return new NotificationSendResult(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to deliver {EventType} email notification for user {UserId}.",
                eventType,
                recipientUserId ?? "(none)");
            return new NotificationSendResult(false, Error: ex.Message);
        }
    }
}
