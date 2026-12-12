using Microsoft.Extensions.Options;

namespace ClinicBooking.Services;

public class AppointmentReminderBackgroundService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IOptions<ClinicOptions> options,
    ILogger<AppointmentReminderBackgroundService> logger) : BackgroundService
{
    private readonly TimeSpan _pollInterval = TimeSpan.FromMinutes(
        Math.Max(1, options.Value.ReminderPollIntervalMinutes));

    public async Task RunSinglePassAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var reminderService = scope.ServiceProvider.GetRequiredService<AppointmentReminderService>();
            var result = await reminderService.ProcessDueRemindersAsync(cancellationToken);
            if (result.SentCount > 0 || result.FailedCount > 0)
            {
                logger.LogInformation(
                    "Reminder pass completed: {DueCount} due, {SentCount} sent, {FailedCount} failed.",
                    result.DueCount,
                    result.SentCount,
                    result.FailedCount);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected error during appointment reminder background pass; continuing safely.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunSinglePassAsync(stoppingToken);

            using var timer = new PeriodicTimer(_pollInterval, timeProvider);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunSinglePassAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}
