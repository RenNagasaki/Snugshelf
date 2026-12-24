using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>Test seam of the loader: points where a test makes a load fail or a start end early, without a sleep.</summary>
public interface IAddonLoaderSeam
{
    /// <summary>Runs right after the store upgrade of an addon committed; a throw fails the load at that point.</summary>
    Task AfterStoreUpgradeAsync(string addonId, CancellationToken cancellationToken);

    /// <summary>Asked once the host started; <c>false</c> treats the start as ending before that (no promotion).</summary>
    bool HostStarted();
}

public sealed class NoAddonLoaderSeam : IAddonLoaderSeam
{
    public Task AfterStoreUpgradeAsync(string addonId, CancellationToken cancellationToken) => Task.CompletedTask;

    public bool HostStarted() => true;
}

/// <summary>
/// The pending versions the loader loaded in this process (ADDONS.md 7.3 (5), work package scope item 10). They become
/// the installed versions once the host started; until then a start that ends counts as a failed attempt.
/// </summary>
public sealed partial class AddonPendingPromotions(
    IServiceProvider services,
    IAddonLoaderSeam seam,
    TimeProvider time,
    ILogger<AddonPendingPromotions> logger) : IHostedLifecycleService
{
    private readonly Lock _gate = new();
    private readonly List<(string AddonId, string Version)> _loaded = [];

    internal void Add(string addonId, string version)
    {
        lock (_gate)
            _loaded.Add((addonId, version));
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Every start step is done and the port is open: the loaded pending versions become the installed ones.</summary>
    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        List<(string AddonId, string Version)> loaded;
        lock (_gate)
        {
            loaded = [.. _loaded];
            _loaded.Clear();
        }
        if (loaded.Count == 0 || !seam.HostStarted())
            return;
        // Resolved only here: the OpenAPI document build starts the hosted services without a database.
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        foreach (var (addonId, version) in loaded)
        {
            try
            {
                await PromoteAsync(contexts, time, addonId, version, cancellationToken).ConfigureAwait(false);
                LogPromoted(logger, addonId, version);
            }
#pragma warning disable CA1031 // A failed write is only logged: the next start treats the version as an early-ending start.
            catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogPromotionFailed(logger, e, addonId, version);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// The pending values become the installed ones and <c>PendingAttempts</c> 0; the old version folder stays for the
    /// stale folder cleanup of the next start. A row whose pending version changed meanwhile is left alone.
    /// </summary>
    internal static async Task<bool> PromoteAsync(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time, string addonId, string version,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        var updated = await db.AddonStates.Where(a => a.AddonId == addonId && a.PendingVersion == version)
            .ExecuteUpdateAsync(u => u
                .SetProperty(a => a.InstalledVersion, a => a.PendingVersion!)
                .SetProperty(a => a.ContentDigest, a => a.PendingContentDigest)
                .SetProperty(a => a.TrustedPublisherKey, a => a.PendingPublisherKey)
                .SetProperty(a => a.UnsignedConfirmed, a => a.PendingUnsignedConfirmed)
                .SetProperty(a => a.PendingVersion, (string?)null)
                .SetProperty(a => a.PendingContentDigest, (string?)null)
                .SetProperty(a => a.PendingPublisherKey, (string?)null)
                .SetProperty(a => a.PendingUnsignedConfirmed, false)
                .SetProperty(a => a.PendingAttempts, 0)
                .SetProperty(a => a.UpdatedAt, now)
                .SetProperty(a => a.Version, a => a.Version + 1), cancellationToken)
            .ConfigureAwait(false);
        return updated == 1;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon {AddonId}: version {Version} is installed now")]
    private static partial void LogPromoted(ILogger logger, string addonId, string version);

    [LoggerMessage(Level = LogLevel.Error, Message = "Addon {AddonId}: version {Version} could not be marked installed; the next start rolls it back")]
    private static partial void LogPromotionFailed(ILogger logger, Exception exception, string addonId, string version);
}
