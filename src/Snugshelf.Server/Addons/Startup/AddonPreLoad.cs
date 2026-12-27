using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Packages;
using AddonNoticeRows = Snugshelf.Server.Addons.Repositories.AddonNoticeRows;

namespace Snugshelf.Server.Addons.Startup;

/// <summary>
/// The start work before the loader (ADDONS.md 4.2 step 8a, work package scope item 8), in this order: expire the
/// staging folder, apply <c>RemovePending</c> (never to <c>snugshelf.*</c> rows), delete version folders that are neither installed nor pending, commit
/// the first-party bundle (<see cref="FirstPartyPreLoad"/>), then inspect and commit every <c>*.snugaddon</c> in
/// <c>/config/addons/packages/</c> as a volume package. Takes no lock of its own; the commit takes <c>backup</c> and
/// <c>addon-install:{id}</c>, both free at start.
/// </summary>
public sealed partial class AddonPreLoad(
    IAddonInstaller installer,
    FirstPartyPreLoad firstParty,
    IAddonTrust trust,
    IDbContextFactory<SnugshelfDbContext> contexts,
    IAdminNotices notices,
    SnugshelfSettings settings,
    TimeProvider time,
    ILogger<AddonPreLoad> logger) : IAddonPreLoad
{
    public const string PackagePattern = "*.snugaddon";

    /// <summary>The <c>AddonState.Reason</c> of a row whose removal was applied.</summary>
    public const string RemovedReason = "The addon was removed.";

    /// <summary>The length of <c>AdminNotice.Scope</c>.</summary>
    public const int MaxNoticeScopeLength = 200;

    private const string DigestFolderPrefix = "volume-";

    public static string PackagesRoot(SnugshelfSettings settings) => Path.Combine(AddonLoader.AddonsRoot(settings), AddonLoader.PackagesFolder);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        installer.ExpireStaging();
        await ApplyRemovalsAsync(cancellationToken).ConfigureAwait(false);
        await DeleteStaleVersionFoldersAsync(cancellationToken).ConfigureAwait(false);
        await firstParty.RunAsync(cancellationToken).ConfigureAwait(false);
        await ProcessPackagesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyRemovalsAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // A first-party row cannot be removed (scope item 8); the first-party step clears a stray flag without the folder going.
        var rows = (await db.AddonStates.Where(a => a.RemovePending).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Where(a => !FirstPartyBundleContents.IsFirstPartyId(a.AddonId)).ToList();
        if (rows.Count == 0)
            return;
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        foreach (var row in rows.OrderBy(r => r.AddonId, StringComparer.Ordinal))
        {
            // The folder goes first: a crash before the row write repeats only the row write at the next start.
            var folder = Path.Combine(AddonLoader.AddonsRoot(settings), row.AddonId);
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            row.RemovePending = false;
            row.Status = AddonStatus.Missing;
            row.Reason = RemovedReason;
            row.PendingVersion = null;
            row.PendingContentDigest = null;
            row.PendingPublisherKey = null;
            row.PendingUnsignedConfirmed = false;
            row.PendingAttempts = 0;
            row.UpdatedAt = now;
            LogRemoved(logger, row.AddonId);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteStaleVersionFoldersAsync(CancellationToken cancellationToken)
    {
        List<AddonState> rows;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            rows = await db.AddonStates.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            var folder = Path.Combine(AddonLoader.AddonsRoot(settings), row.AddonId);
            if (!Directory.Exists(folder))
                continue;
            foreach (var version in Directory.EnumerateDirectories(folder))
            {
                var name = Path.GetFileName(version);
                if (string.Equals(name, row.InstalledVersion, StringComparison.Ordinal) || string.Equals(name, row.PendingVersion, StringComparison.Ordinal))
                    continue;
                Directory.Delete(version, recursive: true);
                LogStaleVersion(logger, row.AddonId, name);
            }
        }
    }

    private async Task ProcessPackagesAsync(CancellationToken cancellationToken)
    {
        var root = PackagesRoot(settings);
        var files = Directory.Exists(root)
            ? Directory.EnumerateFiles(root, PackagePattern, new EnumerationOptions { MatchCasing = MatchCasing.CaseSensitive })
                .Order(StringComparer.Ordinal).ToList()
            : [];
        foreach (var path in files)
            await ProcessPackageAsync(path, cancellationToken).ConfigureAwait(false);
        await ClearRefusalsOfGoneFilesAsync(files.Where(File.Exists).Select(f => NoticeScope(Path.GetFileName(f))).ToList(), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task ProcessPackageAsync(string path, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(path);
        try
        {
            switch (await KnownAsync(path, cancellationToken).ConfigureAwait(false))
            {
                case Known.Waiting:
                    return;
                case Known.Done:
                    File.Delete(path);
                    LogPackageDone(logger, name);
                    return;
            }

            AddonOutcome<AddonInspection> inspected;
            await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
                inspected = await installer.InspectAsync(file, new AddonInspectRequest(null, AddonPackageSource.Volume, name), cancellationToken)
                    .ConfigureAwait(false);
            if (inspected.Problem is { } refused)
            {
                await RefuseAsync(name, refused.Message, cancellationToken).ConfigureAwait(false);
                return;
            }
            var committed = await installer.CommitAsync(inspected.Value!.Token, confirmUnsigned: false, userId: null, cancellationToken).ConfigureAwait(false);
            if (committed.Problem is { } failed)
            {
                await RefuseAsync(name, failed.Message, cancellationToken).ConfigureAwait(false);
                return;
            }
            var done = committed.Value!;
            if (done.AwaitingConfirmation)
            {
                await RaiseAwaitingAsync(done, cancellationToken).ConfigureAwait(false);
                return;
            }
            File.Delete(path);
            LogPackageDone(logger, name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await RefuseAsync(name, $"The file cannot be read: {e.Message}", cancellationToken).ConfigureAwait(false);
        }
    }

    private enum Known
    {
        No,
        Waiting,
        Done,
    }

    /// <summary>
    /// Whether the file's content is already installed or pending: still waiting for a confirmation (skip it), or no
    /// longer waiting (delete it). A failed row or a missing version folder takes the package again (repair, reinstall).
    /// </summary>
    private async Task<Known> KnownAsync(string path, CancellationToken cancellationToken)
    {
        if (new FileInfo(path).Length > (long)settings.Addons.MaxPackageMiB * 1024 * 1024)
            return Known.No;
        if (await DigestAsync(path, cancellationToken).ConfigureAwait(false) is not { } digest)
            return Known.No;

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.AddonStates.AsNoTracking()
            .Where(a => a.ContentDigest == digest || a.PendingContentDigest == digest)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var trusted = await trust.ReadAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows.Where(r => r.Status != AddonStatus.Failed && !r.RemovePending))
        {
            if (row.ContentDigest == digest && Directory.Exists(VersionFolder(row.AddonId, row.InstalledVersion)))
                return row.Status == AddonStatus.AwaitingConfirmation ? Known.Waiting : Known.Done;
            if (row.PendingVersion is { } pending && row.PendingContentDigest == digest && Directory.Exists(VersionFolder(row.AddonId, pending)))
                return AddonPendingConfirmation.Waits(row, trusted) ? Known.Waiting : Known.Done;
        }
        return Known.No;
    }

    /// <summary>
    /// The content digest of the package, extracted with the limits of an inspection so a hostile archive cannot
    /// make the start read without bound; null when the reader refuses it (the inspection then names the reason).
    /// </summary>
    private async Task<string?> DigestAsync(string path, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(AddonInstaller.StagingRoot(settings), DigestFolderPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var result = await AddonPackageReader.ExtractAsync(file, folder, AddonPackageLimits.ForMaxPackageMiB(settings.Addons.MaxPackageMiB), cancellationToken)
                .ConfigureAwait(false);
            return result is AddonPackageExtracted extracted ? extracted.Content.Digest : null;
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    private async Task RefuseAsync(string name, string reason, CancellationToken cancellationToken)
    {
        LogPackageRefused(logger, name, reason);
        await notices.RaiseAsync(AdminNoticeSeverity.Warning, AddonErrors.PackageRefused, NoticeScope(name),
            AddonNoticeText.Truncate($"The package {name} in the packages folder was refused: {reason}"), cancellationToken).ConfigureAwait(false);
    }

    private Task RaiseAwaitingAsync(AddonCommitted committed, CancellationToken cancellationToken)
    {
        var signer = committed.KeyFingerprint is { } fingerprint ? $"signed by the unknown key {fingerprint}" : "unsigned";
        var message = committed.Kind == AddonInstallKind.Pending
            ? $"Version {committed.Version} of addon {committed.AddonId} from the packages folder is {signer} and waits for a confirmation."
            : $"Addon {committed.AddonId} {committed.Version} from the packages folder is {signer} and waits for a confirmation.";
        return notices.RaiseAsync(AdminNoticeSeverity.Warning, AddonErrors.AwaitingConfirmation, committed.AddonId, AddonNoticeText.Truncate(message),
            cancellationToken);
    }

    private async Task ClearRefusalsOfGoneFilesAsync(IReadOnlyCollection<string> present, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var scopes = await db.AdminNotices.AsNoTracking().Where(n => n.Code == AddonErrors.PackageRefused).Select(n => n.Scope)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var gone = scopes.Where(s => !present.Contains(s, StringComparer.Ordinal)).ToList();
        await AddonNoticeRows.ClearAsync(db, AddonErrors.PackageRefused, gone, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The notice scope of a package file: its name, or for a name longer than the scope column a prefix plus a hash of
    /// the whole name, so two long names never share a notice.
    /// </summary>
    public static string NoticeScope(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        if (fileName.Length <= MaxNoticeScopeLength)
            return fileName;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fileName)))[..16];
        return fileName[..(MaxNoticeScopeLength - hash.Length - 1)] + "~" + hash;
    }

    private string VersionFolder(string addonId, string version) => Path.Combine(AddonLoader.AddonsRoot(settings), addonId, version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon {AddonId} removed: its folder is deleted, its data kept")]
    private static partial void LogRemoved(ILogger logger, string addonId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon {AddonId}: stale version folder {Version} deleted")]
    private static partial void LogStaleVersion(ILogger logger, string addonId, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Volume package {File} installed and deleted")]
    private static partial void LogPackageDone(ILogger logger, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Volume package {File} refused: {Reason}")]
    private static partial void LogPackageRefused(ILogger logger, string file, string reason);
}
