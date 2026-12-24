using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Api;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Addons.Repositories;

/// <summary>
/// Job <c>addon-update-check</c> (work package scope item 11): reads every repository live; an unreachable or invalid
/// one records <c>LastError</c> and raises <c>addon.repository_unreachable</c> (Warning, scope = repository id). Per
/// <c>AddonState</c> row with an installed folder, without <c>RemovePending</c> and not <c>snugshelf.*</c>, the newest
/// entry with a version above the pending (else the installed) version and a matching contract range and
/// <c>minServerVersion</c> sets <c>UpdateVersion</c> and <c>UpdateRepositoryId</c> and raises
/// <c>addon.update_available</c> (Info, scope = addon id) when the found version changed; none clears both and the
/// notice. A row whose update came from a repository that failed this run keeps its values. Other rows get the columns
/// cleared. <c>Job.Result</c>: <c>repositories</c>, <c>failed</c>, <c>updates</c>.
/// </summary>
public sealed partial class AddonUpdateCheckJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    AddonIndexReader indexes,
    IAdminNotices notices,
    ISystemInfo system,
    SnugshelfSettings settings,
    TimeProvider time,
    ILogger<AddonUpdateCheckJob> logger) : IJobHandler
{
    private const int MaxAttempts = 3;

    public string Kind => JobKinds.AddonUpdateCheck;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<AddonRepository> repositories;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            repositories = await db.AddonRepositories.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        repositories = [.. repositories.OrderBy(r => r.CreatedAt).ThenBy(r => r.Url, StringComparer.Ordinal)];

        var read = new List<(AddonRepository Repository, AddonRepositoryIndex Index)>();
        var failed = 0;
        var done = 0;
        foreach (var repository in repositories)
        {
            var outcome = await indexes.ReadAsync(repository.Url, cancellationToken).ConfigureAwait(false);
            if (outcome.Value is { } index)
                read.Add((repository, index));
            else
                failed++;
            await RecordReadAsync(repository, outcome.Problem?.Message, cancellationToken).ConfigureAwait(false);
            context.ReportProgress(0.8 * ++done / repositories.Count);
        }

        var updates = await ApplyAsync(read, cancellationToken).ConfigureAwait(false);
        context.SetResult(new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["repositories"] = repositories.Count,
            ["failed"] = failed,
            ["updates"] = updates,
        });
        LogFinished(logger, repositories.Count, failed, updates);
    }

    private async Task RecordReadAsync(AddonRepository repository, string? error, CancellationToken cancellationToken)
    {
        var scope = AddonNoticeRows.RepositoryScope(repository.Id);
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = await db.AddonRepositories.SingleOrDefaultAsync(r => r.Id == repository.Id, cancellationToken).ConfigureAwait(false);
            if (row is null)
                return;
            row.LastCheckedAt = time.GetUtcNow();
            row.LastError = error is null || error.Length <= AddonRepository.MaxErrorLength ? error : error[..AddonRepository.MaxErrorLength];
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Removed meanwhile: nothing to record.
                return;
            }
            if (error is null)
                await AddonNoticeRows.ClearAsync(db, AddonErrors.RepositoryUnreachable, [scope], cancellationToken).ConfigureAwait(false);
        }
        if (error is not null)
        {
            LogUnreachable(logger, repository.Url, error);
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, AddonErrors.RepositoryUnreachable, scope,
                AddonNoticeText.Truncate($"The addon repository {repository.Name} ({repository.Url}) could not be read: {error}"), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<int> ApplyAsync(List<(AddonRepository Repository, AddonRepositoryIndex Index)> read, CancellationToken cancellationToken)
    {
        var serverVersion = system.Get().Version;
        var readIds = read.Select(r => r.Repository.Id).ToHashSet();
        var root = AddonLoader.AddonsRoot(settings);
        List<string> addonIds;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            addonIds = await db.AddonStates.AsNoTracking().Select(a => a.AddonId).ToListAsync(cancellationToken).ConfigureAwait(false);

        var updates = 0;
        foreach (var addonId in addonIds.Order(StringComparer.Ordinal))
        {
            for (var attempt = 1; ; attempt++)
            {
                await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                var row = await db.AddonStates.SingleOrDefaultAsync(a => a.AddonId == addonId, cancellationToken).ConfigureAwait(false);
                if (row is null)
                    break;
                var eligible = !row.RemovePending && !row.AddonId.StartsWith(AddonManifestParser.ReservedIdPrefix, StringComparison.Ordinal)
                    && Directory.Exists(Path.Combine(root, row.AddonId, row.InstalledVersion));
                var found = eligible ? Newest(row, read, serverVersion) : null;
                if (found is null && eligible && row.UpdateRepositoryId is { } previous && !readIds.Contains(previous))
                {
                    updates += row.UpdateVersion is null ? 0 : 1;
                    break;
                }
                var changed = found is not null && (found.Value.Version != row.UpdateVersion || found.Value.RepositoryId != row.UpdateRepositoryId);
                var now = time.GetUtcNow();
                row.UpdateVersion = found?.Version;
                row.UpdateRepositoryId = found?.RepositoryId;
                if (eligible)
                    row.UpdateCheckedAt = now;
                if (db.Entry(row).State == EntityState.Modified)
                    row.UpdatedAt = now;
                try
                {
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
                {
                    // An install, removal or confirmation changed the row; decide again on the fresh row.
                    continue;
                }
                if (found is { } update)
                {
                    updates++;
                    if (changed)
                    {
                        await notices.RaiseAsync(AdminNoticeSeverity.Info, AddonErrors.UpdateAvailable, row.AddonId,
                            $"Version {update.Version} of addon {row.AddonId} is available (installed: {row.InstalledVersion}).", cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                else
                {
                    await AddonNoticeRows.ClearAsync(db, AddonErrors.UpdateAvailable, [row.AddonId], cancellationToken).ConfigureAwait(false);
                }
                break;
            }
        }
        return updates;
    }

    private static (string Version, Guid RepositoryId)? Newest(AddonState row, List<(AddonRepository Repository, AddonRepositoryIndex Index)> read,
        string serverVersion)
    {
        if (!SemanticVersion.TryParse(row.PendingVersion ?? row.InstalledVersion, out var baseline))
            return null;
        (AddonIndexEntry Entry, Guid RepositoryId)? best = null;
        foreach (var (repository, index) in read)
        {
            foreach (var entry in index.Addons)
            {
                if (entry.Id != row.AddonId || entry.ParsedVersion <= baseline
                    || AddonEntryCompatibility.Check(entry, ContractInfo.Version, serverVersion) is not null)
                    continue;
                if (best is null || entry.ParsedVersion > best.Value.Entry.ParsedVersion)
                    best = (entry, repository.Id);
            }
        }
        return best is { } b ? (b.Entry.Version, b.RepositoryId) : null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Addon repository {Url} could not be read: {Error}")]
    private static partial void LogUnreachable(ILogger logger, string url, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon update check: {Repositories} repositories, {Failed} failed, {Updates} updates")]
    private static partial void LogFinished(ILogger logger, int repositories, int failed, int updates);
}

/// <summary>
/// Timer <c>addon-update-check</c>: daily at 05:00 in <c>Server:TimeZone</c> it enqueues the job of the same name, only
/// while at least one repository exists. Services are resolved at the run (the OpenAPI export builds timers without a
/// database).
/// </summary>
public sealed class AddonUpdateCheckTimer(IServiceProvider services) : IScheduledTimer
{
    public const string TimerName = "addon-update-check";

    public string Name => TimerName;

    public string Cron => "0 5 * * *";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await db.AddonRepositories.AnyAsync(cancellationToken).ConfigureAwait(false))
                return;
        }
        await services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.AddonUpdateCheck), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Where the update of an addon comes from (<c>POST /addons/{id}/update</c>).</summary>
public interface IAddonUpdateService
{
    /// <summary>
    /// URL, hash, size and download target of the row's <c>UpdateVersion</c>, read from its repository's live index:
    /// 404 <c>addon.not_found</c> for an unknown id, 409 <c>addon.no_update</c> without an update or when the index no
    /// longer lists it, the download or schema failure of the index otherwise.
    /// </summary>
    Task<AddonOutcome<AddonRepositoryPackage>> ResolveAsync(string addonId, CancellationToken cancellationToken);
}

public sealed class AddonUpdateService(IDbContextFactory<SnugshelfDbContext> contexts, AddonIndexReader indexes) : IAddonUpdateService
{
    public async Task<AddonOutcome<AddonRepositoryPackage>> ResolveAsync(string addonId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        AddonState? row;
        AddonRepository? repository = null;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            row = await db.AddonStates.AsNoTracking().SingleOrDefaultAsync(a => a.AddonId == addonId, cancellationToken).ConfigureAwait(false);
            if (row?.UpdateRepositoryId is { } repositoryId)
                repository = await db.AddonRepositories.AsNoTracking().SingleOrDefaultAsync(r => r.Id == repositoryId, cancellationToken).ConfigureAwait(false);
        }
        if (row is null)
            return new AddonProblem(StatusCodes.Status404NotFound, AddonErrors.NotFound, "The addon does not exist.");
        if (row.UpdateVersion is not { } version || repository is null)
            return NoUpdate();
        var read = await indexes.ReadAsync(repository.Url, cancellationToken).ConfigureAwait(false);
        if (read.Value is not { } index)
            return read.Problem!;
        var entry = index.Addons.FirstOrDefault(e => e.Id == addonId && e.Version == version);
        if (entry is null)
            return NoUpdate();
        return AddonRepositoryService.Source(repository.Id, new Uri(repository.Url), entry);
    }

    private static AddonProblem NoUpdate() =>
        new AddonProblem(StatusCodes.Status409Conflict, AddonInstallErrors.NoUpdate, "No update was found for the addon.");
}
