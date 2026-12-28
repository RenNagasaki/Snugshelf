using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Api;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>
/// Pending versions (ADDONS.md 7.3 (5), work package scope item 10): an enabled row's pending version loads first with
/// <c>PendingAttempts</c> 1 and becomes the installed one once the host started (<see cref="AddonPendingPromotions"/>).
/// A failure before its store upgrade committed, a missing folder or a start that ended early discards it and the
/// installed version loads in the same start with notice <c>addon.update_failed</c>.
/// </summary>
public sealed partial class AddonLoader
{
    public const string DidNotCompleteStart = "The new version did not complete the start.";

    /// <summary>
    /// Returns the row whose installed version loads next (with <c>UpdateFailed</c> when this start discarded the
    /// pending version), or a null row when the pending version decided the outcome.
    /// </summary>
    private async Task<(AddonState? Installed, bool UpdateFailed)> LoadPendingAsync(AddonState row, string root, IConfiguration resolved,
        BuiltInContributionNames builtIns, CancellationToken cancellationToken)
    {
        var pending = row.PendingVersion!;
        var folder = Path.Combine(root, row.AddonId, pending);
        if (!Directory.Exists(folder))
        {
            await DiscardPendingAsync(row, $"The folder of the new version {pending} is missing.", deleteFolder: false, cancellationToken).ConfigureAwait(false);
            return (row, true);
        }
        if (!await PendingConfirmedAsync(row, cancellationToken).ConfigureAwait(false))
        {
            LogPendingWaits(logger, row.AddonId, pending);
            await RaiseAwaitingConfirmationAsync(row.AddonId, $"Addon {row.AddonId}: the new version {pending} waits for a confirmation.", cancellationToken)
                .ConfigureAwait(false);
            return (row, false);
        }
        if (row.PendingAttempts >= 1)
        {
            if (row.StoreSchemaVersion > InstalledStoreSchema(row, root))
            {
                await PromoteAsync(row, cancellationToken).ConfigureAwait(false);
                return (row, false);
            }
            await DiscardPendingAsync(row, DidNotCompleteStart, deleteFolder: true, cancellationToken).ConfigureAwait(false);
            return (row, true);
        }

        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            await db.AddonStates.Where(a => a.AddonId == row.AddonId && a.PendingVersion == pending)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.PendingAttempts, 1).SetProperty(a => a.Version, a => a.Version + 1), cancellationToken)
                .ConfigureAwait(false);
        }
        var subject = new AddonSignatureSubject(row.AddonId, folder, row.PendingContentDigest, row.PendingPublisherKey, row.PendingUnsignedConfirmed,
            Pending: true);
        var attempt = new LoadAttempt();
        LoadedAddon loaded;
        try
        {
            loaded = await LoadOneAsync(row, pending, subject, attempt, resolved, new AddonTakenNames(builtIns, registry.Addons, legacyOperations), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (AddonLoadException e)
        {
            if (!attempt.StoreUpgraded)
            {
                await DiscardPendingAsync(row, e.Message, deleteFolder: true, cancellationToken).ConfigureAwait(false);
                return (row, true);
            }
            // The previous version would refuse the upgraded store, so the new one stays installed as failed.
            await PromoteAsync(row, cancellationToken).ConfigureAwait(false);
            await FailAsync(row.AddonId, e, cancellationToken).ConfigureAwait(false);
            return (null, false);
        }
        await CommitLoadedAsync(loaded, row.PendingContentDigest, clearUpdateFailed: true, cancellationToken).ConfigureAwait(false);
        promotions.Add(row.AddonId, pending);
        return (null, false);
    }

    /// <summary>The rule of the installer's confirmation (<see cref="AddonPendingConfirmation"/>) against the keys trusted now.</summary>
    private async Task<bool> PendingConfirmedAsync(AddonState row, CancellationToken cancellationToken) =>
        !AddonPendingConfirmation.Waits(row, await trust.ReadAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>The installed version's <c>storeSchemaVersion</c>; <see cref="int.MaxValue"/> when its manifest cannot be read.</summary>
    private static int InstalledStoreSchema(AddonState row, string root)
    {
        try
        {
            return AddonManifestParser.Read(Path.Combine(root, row.AddonId, row.InstalledVersion), row.AddonId, row.InstalledVersion,
                FirstPartyBundleContents.IsFirstPartyId(row.AddonId)).StoreSchemaVersion;
        }
        catch (AddonManifestException)
        {
            return int.MaxValue;
        }
    }

    /// <summary>The pending values become the installed ones in the row and in <paramref name="row"/>.</summary>
    private async Task PromoteAsync(AddonState row, CancellationToken cancellationToken)
    {
        await AddonPendingPromotions.PromoteAsync(contexts, time, row.AddonId, row.PendingVersion!, cancellationToken).ConfigureAwait(false);
        LogPromotedAtStart(logger, row.AddonId, row.PendingVersion!);
        row.InstalledVersion = row.PendingVersion!;
        row.ContentDigest = row.PendingContentDigest;
        row.TrustedPublisherKey = row.PendingPublisherKey;
        row.UnsignedConfirmed = row.PendingUnsignedConfirmed;
        ClearPending(row);
    }

    /// <summary>
    /// Clears the pending values, deletes the pending folder when asked and raises <c>addon.update_failed</c>; for a
    /// <c>snugshelf.*</c> version the message ends with its content digest (work package scope item 7).
    /// </summary>
    private async Task DiscardPendingAsync(AddonState row, string reason, bool deleteFolder, CancellationToken cancellationToken)
    {
        var pending = row.PendingVersion!;
        var pendingDigest = row.PendingContentDigest;
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            await db.AddonStates.Where(a => a.AddonId == row.AddonId && a.PendingVersion == pending)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(a => a.PendingVersion, (string?)null)
                    .SetProperty(a => a.PendingContentDigest, (string?)null)
                    .SetProperty(a => a.PendingPublisherKey, (string?)null)
                    .SetProperty(a => a.PendingUnsignedConfirmed, false)
                    .SetProperty(a => a.PendingAttempts, 0)
                    .SetProperty(a => a.UpdatedAt, now)
                    .SetProperty(a => a.Version, a => a.Version + 1), cancellationToken)
                .ConfigureAwait(false);
        }
        ClearPending(row);
        if (deleteFolder && !string.Equals(pending, row.InstalledVersion, StringComparison.Ordinal))
            DeletePendingFolder(row.AddonId, Path.Combine(AddonsRoot(settings), row.AddonId, pending));
        var text = reason.Length <= AddonState.MaxReasonLength ? reason : reason[..AddonState.MaxReasonLength];
        LogPendingDiscarded(logger, row.AddonId, pending, text);
        var message = $"Addon {row.AddonId}: the new version {pending} was not installed, version {row.InstalledVersion} stays: {text}";
        message = FirstPartyBundleContents.IsFirstPartyId(row.AddonId) && pendingDigest is not null
            ? FirstPartyUpdateFailures.Message(message, pendingDigest)
            : AddonNoticeText.Truncate(message);
        await notices.RaiseAsync(AdminNoticeSeverity.Warning, AddonErrors.UpdateFailed, row.AddonId, message, cancellationToken).ConfigureAwait(false);
    }

    private void DeletePendingFolder(string addonId, string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The stale folder cleanup of the next start removes it, since it is no longer the pending version.
            LogPendingFolderKept(logger, e, addonId, folder);
        }
    }

    private static void ClearPending(AddonState row)
    {
        row.PendingVersion = null;
        row.PendingContentDigest = null;
        row.PendingPublisherKey = null;
        row.PendingUnsignedConfirmed = false;
        row.PendingAttempts = 0;
    }

    /// <summary>Raises <c>addon.awaiting_confirmation</c> unless one is open already (the start steps raise it for volume packages).</summary>
    private async Task RaiseAwaitingConfirmationAsync(string addonId, string message, CancellationToken cancellationToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await db.AdminNotices.AnyAsync(n => n.Code == AddonErrors.AwaitingConfirmation && n.Scope == addonId, cancellationToken).ConfigureAwait(false))
                return;
        }
        await notices.RaiseAsync(AdminNoticeSeverity.Warning, AddonErrors.AwaitingConfirmation, addonId, AddonNoticeText.Truncate(message), cancellationToken)
            .ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon {AddonId}: the new version {Version} waits for a confirmation and is not loaded")]
    private static partial void LogPendingWaits(ILogger logger, string addonId, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Addon {AddonId}: the new version {Version} was discarded: {Reason}")]
    private static partial void LogPendingDiscarded(ILogger logger, string addonId, string version, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon {AddonId}: version {Version} is installed now, its store upgrade committed in an earlier start")]
    private static partial void LogPromotedAtStart(ILogger logger, string addonId, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Addon {AddonId}: the discarded folder {Folder} could not be deleted")]
    private static partial void LogPendingFolderKept(ILogger logger, Exception exception, string addonId, string folder);
}
