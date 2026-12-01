using Personalaffe.Application.Acts;
using Personalaffe.Application.Acts.Files;
using Personalaffe.Application.Ports;

namespace Personalaffe.Api.Hosting;

/// <summary>
/// The clock behind the Trash's period and the storage tidy-up: a sweep on
/// start and one every hour, inside the application and nowhere else
/// (<c>docs/mvp-plan.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// <strong>Two sweeps, one loop.</strong> The Trash's purge and the storage
/// tidy-up answer different questions, but they are the same kind of work on
/// the same clock and there is no reason for two timers. <strong>They are
/// independent</strong>: one that throws is logged and the other still runs,
/// and the next hour happens anyway.
/// </para>
/// <para>
/// <strong>The Scratchpad is not swept.</strong> Nothing in it expires; an
/// entry goes only when it is deleted or the owner confirms a Cleanup
/// (<c>CleanUpTheScratchpad</c>).
/// </para>
/// <para>
/// <strong>The tidy-up goes last</strong>, after the purge has removed the rows
/// and the bytes it was asked to: anything the purge left behind because it was
/// interrupted is an orphan by the time the tidy-up looks, and is gone in the
/// same round rather than an hour later.
/// </para>
/// <para>
/// <strong>The interval is a constant and not a variable.</strong> An operator
/// has no reason to tune how often a sweep runs — what they might want to change
/// is how long things are kept, and that is
/// <see cref="RetentionSettings.Variable"/>. One fewer knob is one fewer thing
/// an instance can be wrong about.
/// </para>
/// <para>
/// <strong>It sweeps at start</strong>, before the first tick, which is what
/// makes a week of downtime cost nothing: the purge works from a deadline and
/// not from what it did last, so the first one after an outage removes
/// everything that expired during it.
/// </para>
/// <para>
/// A sweep that throws is logged and the next one happens anyway. The purge is
/// the only thing in the product that destroys the owner's content without
/// being asked to; a background loop that dies quietly and leaves it growing forever
/// is the failure worth spending a try/catch on.
/// </para>
/// </remarks>
public sealed class RetentionService(
    IServiceScopeFactory scopeFactory,
    RetentionSettings retention,
    TimeProvider clock,
    ILogger<RetentionService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Trash retention is {Retention}; sweeping every {Interval}.",
            retention.Described(),
            Interval);

        using var timer = new PeriodicTimer(Interval, clock);

        do
        {
            await SweepTheTrashAsync(stoppingToken);
            await TidyTheStorageAsync(stoppingToken);
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private async Task SweepTheTrashAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var purge = scope.ServiceProvider.GetRequiredService<PurgeTheTrash>();

            var swept = await purge.ExecuteAsync(stoppingToken);

            if (!swept.Swept)
            {
                logger.LogDebug("Another instance is sweeping the Trash; skipped this round.");
                return;
            }

            foreach (var failure in swept.Failed)
            {
                logger.LogError(
                    failure.Reason,
                    "Sweeping the {Application} Trash failed. The next sweep will try it again.",
                    failure.Application);
            }

            if (swept.Total == 0)
            {
                logger.LogDebug("Swept the Trash; nothing had expired.");
                return;
            }

            // Counts, per application. Never a name and never a word of what
            // the owner wrote: this line ends up in whatever the operator ships
            // their logs to.
            logger.LogInformation(
                "Swept the Trash: removed {Total} expired item(s), {Removed}.",
                swept.Total,
                string.Join(", ", swept.Removed.Select(from => $"{from.Application}: {from.Count}")));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The instance is stopping. Nothing to report and nothing half-done:
            // the sweep is safe to interrupt and safe to run again.
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Sweeping the Trash failed. The next sweep will try again.");
        }
    }

    private async Task TidyTheStorageAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var tidy = scope.ServiceProvider.GetRequiredService<TidyTheStorage>();

            // The margin, worked out here and nowhere else. What is newer than
            // this is an upload that may still be arriving, and the whole safety
            // of the tidy-up is that it does not touch one.
            var removed = await tidy.ExecuteAsync(
                clock.GetUtcNow() - TidyTheStorage.Margin, stoppingToken);

            if (removed == 0)
            {
                logger.LogDebug("Tidied the storage volume; nothing was left over.");
                return;
            }

            // A count and nothing else. What went was never the owner's content
            // — an upload that failed, or bytes whose row is already gone — but
            // an operator watching their disk should still see that it happened.
            logger.LogInformation(
                "Tidied the storage volume: removed {Removed} file(s) nothing pointed at.", removed);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Tidying the storage volume failed. The next sweep will try again.");
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
