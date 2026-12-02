using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;

namespace Snugshelf.Streaming.LiveTv.Schedule.Jobs;

/// <summary>
/// Load model of the materialized window (work package "Materialization, rating and job", GAP-7): once per minute it
/// requests <c>Extend</c> for every channel whose materialized end lies before <c>now + HorizonHours - 1 h</c>, and on its
/// first successful round after the start for every channel (which also recomputes ratings the in-memory trigger queue
/// lost). Channels whose owner is disabled or missing are skipped in every round: their run ends without writes
/// (<c>livetv.ownerMissing</c>), so requesting it would only add a job row per minute; enabling the owner makes the
/// channel due again on the next round. Requests merge while queued, so a slow job never piles up runs. A module hosted
/// service like <c>ScanTriggerService</c>; missed rounds are not caught up.
/// </summary>
public sealed partial class ChannelScheduleTicker(IServiceProvider services, TimeProvider time, ILogger<ChannelScheduleTicker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>How far below the horizon a window may shrink before the ticker requests <c>Extend</c>.</summary>
    public static readonly TimeSpan Hysteresis = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SnugshelfSettings settings;
        try
        {
            settings = services.GetRequiredService<SnugshelfSettings>();
        }
#pragma warning disable CA1031 // OpenAPI export at build time: without valid settings there is nothing to schedule.
        catch (Exception)
#pragma warning restore CA1031
        {
            return;
        }
        var first = true;
        try
        {
            // One timer per round instead of PeriodicTimer: a clock jump (FakeTimeProvider) would fire once per missed period.
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Interval, time, stoppingToken).ConfigureAwait(false);
                if (await RoundAsync(settings, first, stoppingToken).ConfigureAwait(false) is not null)
                    first = false;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown: queued jobs survive the restart, the next start runs a first round again.
        }
    }

    /// <summary>
    /// One round: the channels requested (sorted by id), or null when the round failed (logged; a failed first round is
    /// repeated as the first one).
    /// </summary>
    public async Task<IReadOnlyList<Guid>?> RoundAsync(SnugshelfSettings settings, bool firstRound, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            var edge = time.GetUtcNow() + TimeSpan.FromHours(settings.LiveTv.HorizonHours) - Hysteresis;
            var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
            List<Guid> due;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                var channels = await db.Channels.AsNoTracking()
                    .Where(c => db.Users.Any(u => u.Id == c.OwnerUserId && !u.Disabled))
                    .Select(c => new
                    {
                        c.Id,
                        End = db.ChannelPrograms.Where(p => p.ChannelId == c.Id).OrderByDescending(p => p.EndsAt).Select(p => (DateTimeOffset?)p.EndsAt)
                            .FirstOrDefault(),
                    })
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                due = [.. channels.Where(c => firstRound || c.End is not { } end || end < edge).Select(c => c.Id).Order()];
            }
            if (due.Count > 0)
            {
                var requests = services.GetRequiredService<IChannelScheduleRequests>();
                await requests.RequestAsync([.. due.Select(id => new ChannelScheduleRequest(id, ChannelScheduleOperation.Extend))], cancellationToken)
                    .ConfigureAwait(false);
            }
            return due;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogRoundFailed(logger, e);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The channel schedule ticker could not request extensions")]
    private static partial void LogRoundFailed(ILogger logger, Exception exception);
}
