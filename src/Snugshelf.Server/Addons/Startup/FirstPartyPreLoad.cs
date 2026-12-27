using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Loading;
using AddonNoticeRows = Snugshelf.Server.Addons.Repositories.AddonNoticeRows;

namespace Snugshelf.Server.Addons.Startup;

/// <summary>
/// The first-party step of the start (work package scope items 3, 6 and 7), run by <see cref="AddonPreLoad"/> before
/// the volume packages: raises <c>addon.first_party_invalid</c> per skipped bundled file and clears it for files that
/// are fine or gone, then commits every valid bundled package in ordinal file name order through the installer with
/// <see cref="AddonInspectRequest.IsFirstParty"/>; the installer's first-party version rule decides what changes, and
/// its 409 <c>addon.version_not_newer</c> means "up to date". A package whose digest an unacknowledged
/// <c>addon.update_failed</c> notice of its addon names is held back. A refusal of the installer raises
/// <c>addon.first_party_invalid</c> for that file too.
/// </summary>
public sealed partial class FirstPartyPreLoad(
    IFirstPartyBundle bundle,
    IAddonInstaller installer,
    IDbContextFactory<SnugshelfDbContext> contexts,
    IAdminNotices notices,
    ILogger<FirstPartyPreLoad> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var contents = await bundle.ReadAsync(cancellationToken).ConfigureAwait(false);
        var refused = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in contents.Invalid)
        {
            await RaiseInvalidAsync(file.FileName, file.Reason, cancellationToken).ConfigureAwait(false);
            refused.Add(AddonPreLoad.NoticeScope(file.FileName));
        }
        foreach (var package in contents.Packages)
        {
            if (await InstallAsync(package, cancellationToken).ConfigureAwait(false) is { } reason)
            {
                LogRefused(logger, package.FileName, reason);
                await RaiseInvalidAsync(package.FileName, reason, cancellationToken).ConfigureAwait(false);
                refused.Add(AddonPreLoad.NoticeScope(package.FileName));
            }
        }
        await ClearInvalidAsync(refused, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Commits <paramref name="package"/> when the version rule says so; the installer's reason when it refuses.</summary>
    private async Task<string?> InstallAsync(FirstPartyPackage package, CancellationToken cancellationToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await FirstPartyUpdateFailures.HoldsBackAsync(db, package.AddonId, package.ContentDigest, cancellationToken).ConfigureAwait(false))
            {
                LogHeldBack(logger, package.AddonId, package.Version, package.FileName);
                return null;
            }
        }
        try
        {
            AddonOutcome<AddonInspection> inspected;
            await using (var file = new FileStream(package.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
                inspected = await installer.InspectAsync(file, new AddonInspectRequest(null, AddonPackageSource.Volume, package.FileName) { IsFirstParty = true },
                    cancellationToken).ConfigureAwait(false);
            if (UpToDate(inspected.Problem))
            {
                LogUpToDate(logger, package.AddonId, package.Version);
                return null;
            }
            if (inspected.Problem is { } problem)
                return problem.Message;
            var committed = await installer.CommitAsync(inspected.Value!.Token, confirmUnsigned: false, userId: null, cancellationToken).ConfigureAwait(false);
            if (UpToDate(committed.Problem))
                return null;
            if (committed.Problem is { } failed)
                return failed.Message;
            var done = committed.Value!;
            LogCommitted(logger, done.AddonId, done.Version, done.Kind, package.FileName);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"The file cannot be read: {e.Message}";
        }
    }

    private static bool UpToDate(AddonProblem? problem) =>
        problem is { Status: StatusCodes.Status409Conflict, Code: AddonInstallErrors.VersionNotNewer };

    private async Task RaiseInvalidAsync(string fileName, string reason, CancellationToken cancellationToken)
    {
        await notices.RaiseAsync(AdminNoticeSeverity.Error, AddonErrors.FirstPartyInvalid, AddonPreLoad.NoticeScope(fileName),
            AddonNoticeText.Truncate($"The bundled package {fileName} was skipped: {reason}"), cancellationToken).ConfigureAwait(false);
    }

    private async Task ClearInvalidAsync(IReadOnlySet<string> refused, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var scopes = await db.AdminNotices.AsNoTracking().Where(n => n.Code == AddonErrors.FirstPartyInvalid).Select(n => n.Scope)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        await AddonNoticeRows.ClearAsync(db, AddonErrors.FirstPartyInvalid, [.. scopes.Where(s => !refused.Contains(s))], cancellationToken)
            .ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "First-party addon {AddonId} {Version} is up to date")]
    private static partial void LogUpToDate(ILogger logger, string addonId, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "First-party addon {AddonId} {Version} committed as {Kind} from {File}")]
    private static partial void LogCommitted(ILogger logger, string addonId, string version, AddonInstallKind kind, string file);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "First-party addon {AddonId} {Version} from {File} is not installed again: it failed before and its addon.update_failed notice is open")]
    private static partial void LogHeldBack(ILogger logger, string addonId, string version, string file);

    [LoggerMessage(Level = LogLevel.Error, Message = "First-party package {File} refused by the installer: {Reason}")]
    private static partial void LogRefused(ILogger logger, string file, string reason);
}
