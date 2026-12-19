using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Jobs.Nightly;

/// <summary>
/// Die nächtliche Kette (D57, D66 Punkt 1) als Timer ab <c>Jobs:NightlyCron</c> in <c>Server:TimeZone</c>: eine feste
/// Liste <see cref="Links"/>, jedes Glied wird erst nach dem Ende des vorigen eingestellt (kein <c>Queued</c>-Vorrat).
/// Glieder ohne Handler (<see cref="JobScheduler.CanRun"/>) überspringt sie ohne Job-Zeile, spätere Meilensteine ändern die
/// Kette also nicht. Der Timer stellt nur ein und wartet über <see cref="JobChanged"/> am <see cref="IEventBus"/> (Abo vor
/// dem Einstellen, danach einmal die Job-Zeile lesen, falls das Ende schon vorbei ist). Scheitert <c>backup</c>
/// (<c>Interrupted</c> zählt wie <c>Failed</c>), setzen <c>housekeeping</c> und <c>trash-purge</c> aus und der Hinweis
/// <see cref="SkippedCode"/> zählt die Nacht; die übrigen Glieder laufen. Andere gescheiterte Glieder halten die Kette
/// nicht an. Beim Herunterfahren endet sie ohne Nachlauf, nach einem Neustart läuft sie erst in der nächsten Nacht.
/// Nimmt <see cref="SettingsLoadResult"/>, weil der OpenAPI-Export die Timer ohne gültige Einstellungen baut.
/// </summary>
public sealed partial class NightlyChain(
    JobScheduler scheduler,
    IEventBus events,
    IServiceProvider services,
    SettingsLoadResult settings,
    ILogger<NightlyChain> logger) : IScheduledTimer
{
    public const string TimerName = "nightly";

    /// <summary>Hinweis der Kette, nicht <c>backup.failed</c> (D66 Punkt 1). Scope leer.</summary>
    public const string SkippedCode = "nightly.housekeeping_skipped";

    /// <summary>Ab so vielen ausgesetzten Nächten (insgesamt, <c>AdminNotice.Count</c>) steigt der Hinweis auf <c>Error</c>.</summary>
    public const int ErrorAfterNights = 7;

    /// <summary>Reihenfolge aus D57, <c>trickplay</c> (D126) zuletzt, weil er beim ersten Lauf Stunden braucht.</summary>
    public static IReadOnlyList<string> Links { get; } =
        [JobKinds.Backup, JobKinds.Housekeeping, JobKinds.TrashPurge, JobKinds.CleanupImportOrphans, JobKinds.DbMaintenance, JobKinds.Trickplay];

    /// <summary>Was nach einem gescheiterten <c>backup</c> in dieser Nacht aussetzt (D57).</summary>
    public static IReadOnlySet<string> SkippedAfterFailedBackup { get; } =
        new HashSet<string>(StringComparer.Ordinal) { JobKinds.Housekeeping, JobKinds.TrashPurge };

    public string Name => TimerName;

    public string Cron => settings.Settings?.Jobs.NightlyCron ?? new JobsSettings().NightlyCron;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        LogStarted(logger);
        JobView? failedBackup = null;
        foreach (var kind in Links)
        {
            if (!scheduler.CanRun(kind))
            {
                LogNoHandler(logger, kind);
                continue;
            }
            if (failedBackup is not null && SkippedAfterFailedBackup.Contains(kind))
            {
                LogSkipped(logger, kind);
                continue;
            }

            var job = await RunLinkAsync(kind, cancellationToken).ConfigureAwait(false);
            if (kind == JobKinds.Backup && job.State != JobState.Succeeded)
            {
                failedBackup = job;
                await RaiseSkippedAsync(job, cancellationToken).ConfigureAwait(false);
            }
        }
        LogFinished(logger);
    }

    /// <summary>Stellt ein Glied ein und wartet auf sein Ende. Liefert seinen Endzustand.</summary>
    private async Task<JobView> RunLinkAsync(string kind, CancellationToken cancellationToken)
    {
        var gate = new Lock();
        Guid? jobId = null;
        var finished = new Dictionary<Guid, JobView>();
        var done = new TaskCompletionSource<JobView>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Abo vor dem Einstellen: Ein schnelles Glied kann enden, bevor EnqueueAsync zurückkehrt.
        using (events.Subscribe<JobChanged>(e =>
        {
            if (!IsFinal(e.Job.State))
                return;
            lock (gate)
            {
                if (jobId is null)
                    finished[e.Job.Id] = e.Job;
                else if (e.Job.Id == jobId)
                    done.TrySetResult(e.Job);
            }
        }))
        {
            var enqueued = await scheduler.EnqueueAsync(new JobRequest(kind), cancellationToken).ConfigureAwait(false);
            lock (gate)
            {
                jobId = enqueued.JobId;
                if (finished.TryGetValue(enqueued.JobId, out var early))
                    done.TrySetResult(early);
            }
            LogLinkQueued(logger, kind, enqueued.JobId);

            var row = await ReadJobAsync(enqueued.JobId, cancellationToken).ConfigureAwait(false);
            if (row is null || IsFinal(row.State))
                done.TrySetResult(row is null ? FinishedWithoutRow(enqueued.JobId, kind) : JobView.From(row));

            var view = await done.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            LogLinkFinished(logger, kind, view.Id, view.State, view.Error);
            return view;
        }
    }

    // Die Zeile kann nur fehlen, wenn sie gelöscht wurde (Restore): dann zählt das Glied als gescheitert.
    private static JobView FinishedWithoutRow(Guid id, string kind) =>
        new(id, kind, JobState.Failed, null, null, null, default, null, null, "jobs.not_found", null);

    private static bool IsFinal(JobState state) => state is JobState.Succeeded or JobState.Failed or JobState.Interrupted;

    private async Task<Job?> ReadJobAsync(Guid id, CancellationToken cancellationToken)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Hinweis je ausgesetzter Nacht: <c>Warning</c>, ab der <see cref="ErrorAfterNights"/>. Nacht <c>Error</c>. Gezählt wird
    /// insgesamt (<c>AdminNotice.Count</c> wird nie zurückgesetzt), der Text nennt den Beginn der Zählung.
    /// </summary>
    private async Task RaiseSkippedAsync(JobView backup, CancellationToken cancellationToken)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        int nights;
        DateTimeOffset? since;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var existing = await db.AdminNotices.AsNoTracking().Where(n => n.Code == SkippedCode && n.Scope == string.Empty)
                .Select(n => new { n.Count, n.CreatedAt }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            nights = (existing?.Count ?? 0) + 1;
            since = existing?.CreatedAt;
        }
        var severity = nights >= ErrorAfterNights ? AdminNoticeSeverity.Error : AdminNoticeSeverity.Warning;
        var message = $"The nightly backup failed (job {backup.Id}, {backup.State}: {backup.Error ?? "no error code"}), so housekeeping and "
            + $"the trash purge were skipped tonight. Retention periods are not applied until a backup succeeds. Skipped nights: {nights}"
            + (since is { } s ? $" since {s:u}." : ".");
        await services.GetRequiredService<IAdminNotices>().RaiseAsync(severity, SkippedCode, string.Empty, message, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Nightly chain started")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Nightly chain finished")]
    private static partial void LogFinished(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Nightly chain: no handler for {Kind}, skipped")]
    private static partial void LogNoHandler(ILogger logger, string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Nightly chain: {Kind} skipped because the backup failed")]
    private static partial void LogSkipped(ILogger logger, string kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Nightly chain: {Kind} queued as job {JobId}")]
    private static partial void LogLinkQueued(ILogger logger, string kind, Guid jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Nightly chain: {Kind} job {JobId} finished: {State} {Error}")]
    private static partial void LogLinkFinished(ILogger logger, string kind, Guid jobId, JobState state, string? error);
}
