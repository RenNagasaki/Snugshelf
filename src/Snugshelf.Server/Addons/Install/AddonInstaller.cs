using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Api;

namespace Snugshelf.Server.Addons.Install;

/// <summary>
/// The installer of ADDONS.md 7 (work package scope items 5 and 7). Inspect stages the package file and the extracted
/// folder under <c>/config/addons/.staging/&lt;token&gt;/</c> and runs every check; commit runs the digest, signature
/// and version rule checks again under <c>backup</c> and <c>addon-install:{id}</c> and switches the folder in with the
/// row write (a failed write moves the folders back).
/// </summary>
public sealed partial class AddonInstaller(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    SnugshelfSettings settings,
    ISystemInfo system,
    IAddonInstallSeam seam,
    TimeProvider time,
    ILogger<AddonInstaller> logger) : IAddonInstaller
{
    public const string StagingFolder = ".staging";
    public const string PackageFile = "package.snugaddon";
    public const string ContentFolder = "content";
    public static readonly TimeSpan InspectionLifetime = TimeSpan.FromMinutes(30);

    private readonly AddonInspections _inspections = new();

    public static string StagingRoot(SnugshelfSettings settings) => Path.Combine(AddonLoader.AddonsRoot(settings), StagingFolder);

    public async Task<AddonOutcome<AddonInspection>> InspectAsync(Stream package, AddonInspectRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(request);
        DeleteFolders(_inspections.TakeExpired(time.GetUtcNow()));

        var token = AddonInspections.NewToken();
        var folder = Path.Combine(StagingRoot(settings), token);
        Directory.CreateDirectory(folder);
        try
        {
            var outcome = await StageAsync(package, request, token, folder, cancellationToken).ConfigureAwait(false);
            if (outcome.Value is { } inspection)
                DeleteFolders(_inspections.Add(inspection, folder));
            else
                DeleteFolder(folder);
            return outcome;
        }
        catch
        {
            DeleteFolder(folder);
            throw;
        }
    }

    private async Task<AddonOutcome<AddonInspection>> StageAsync(Stream package, AddonInspectRequest request, string token, string folder,
        CancellationToken cancellationToken)
    {
        var maxBytes = (long)settings.Addons.MaxPackageMiB * 1024 * 1024;
        var packagePath = Path.Combine(folder, PackageFile);
        var sha256 = await CopyAsync(package, packagePath, maxBytes, cancellationToken).ConfigureAwait(false);
        if (sha256 is null)
            return Problem(StatusCodes.Status413PayloadTooLarge, AddonInstallErrors.PackageTooLarge,
                $"The package is larger than {settings.Addons.MaxPackageMiB} MiB.");
        if (request.ExpectedSha256 is { } expected && !string.Equals(expected.Trim(), sha256, StringComparison.OrdinalIgnoreCase))
            return Problem(StatusCodes.Status400BadRequest, AddonInstallErrors.HashMismatch, "The SHA-256 of the package differs from the expected hash.");

        var content = Path.Combine(folder, ContentFolder);
        AddonPackageResult extracted;
        await using (var file = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            extracted = await AddonPackageReader.ExtractAsync(file, content, AddonPackageLimits.ForMaxPackageMiB(settings.Addons.MaxPackageMiB), cancellationToken)
                .ConfigureAwait(false);
        if (extracted is AddonPackageRefused refused)
            return PackageInvalid(refused.Reason, $"The package breaks the rule '{refused.Reason}'.");
        var staged = (AddonPackageExtracted)extracted;

        var checkedPackage = CheckManifest(content);
        if (checkedPackage.Problem is { } manifestProblem)
            return manifestProblem;
        var manifest = checkedPackage.Value!;
        if (request.ExpectedEntry is { } entry && (manifest.Id != entry.AddonId || manifest.Version != entry.Version))
            return PackageInvalid(AddonInstallErrors.PackageInvalidReasons.RepositoryEntry,
                $"The package is {manifest.Id} {manifest.Version}, the repository lists {entry.AddonId} {entry.Version}.");

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var trust = await VerifyAsync(db, staged.SignatureJson, staged.Content.SignedText, cancellationToken).ConfigureAwait(false);
        if (trust.Problem is { } signatureProblem)
            return signatureProblem;
        var row = await db.AddonStates.AsNoTracking().SingleOrDefaultAsync(a => a.AddonId == manifest.Id, cancellationToken).ConfigureAwait(false);
        var rule = VersionRule(row, manifest.Version);
        if (rule.Problem is { } versionProblem)
            return versionProblem;

        var signature = trust.Value!;
        return new AddonInspection(token, manifest.Id, manifest.Version, manifest.Names, manifest.Descriptions, manifest.Publisher, manifest.License,
            manifest.Source, manifest.Contributes, signature.Trust, signature.Fingerprint, signature.KeyName, row?.InstalledVersion, row?.PendingVersion,
            rule.Value!.Kind, request.Source, request.SourceLabel, staged.Content.Digest, time.GetUtcNow() + InspectionLifetime);
    }

    /// <summary>Copies at most <paramref name="maxBytes"/> into <paramref name="path"/>; the SHA-256 hex, or null when larger.</summary>
    private static async Task<string?> CopyAsync(Stream source, string path, long maxBytes, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
                return null;
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>The manifest rules of 4.1, the reserved prefix, the <c>contributes</c> size and the compatibility of 4.2.</summary>
    private AddonOutcome<AddonManifest> CheckManifest(string content)
    {
        AddonManifest manifest;
        try
        {
            manifest = AddonManifestParser.ReadForInstall(content);
        }
        catch (AddonManifestException e) when (e.ContributesTooLong)
        {
            return PackageInvalid(AddonInstallErrors.PackageInvalidReasons.ContributesSize, e.Reason);
        }
        catch (AddonManifestException e)
        {
            return PackageInvalid(AddonInstallErrors.PackageInvalidReasons.Manifest, "Invalid manifest: " + e.Reason);
        }
        if (manifest.Id.StartsWith(AddonManifestParser.ReservedIdPrefix, StringComparison.Ordinal))
            return Problem(StatusCodes.Status400BadRequest, AddonInstallErrors.IdReserved,
                $"The id '{manifest.Id}' uses the prefix '{AddonManifestParser.ReservedIdPrefix}', which is reserved for first-party addons.");
        if (IncompatibleReason(manifest, system.Get().Version) is { } incompatible)
            return Problem(StatusCodes.Status400BadRequest, AddonInstallErrors.Incompatible, incompatible.Message,
                AddonInstallErrors.IncompatibleText(incompatible.Reason));
        return manifest;
    }

    /// <summary>
    /// The failing check of <see cref="AddonLoader.CheckCompatibility"/> as a reason key. The loader's rule is probed
    /// with the later checks neutralized, so the order and the rules stay the loader's own.
    /// </summary>
    private static (string Reason, string Message)? IncompatibleReason(AddonManifest manifest, string serverVersion)
    {
        try
        {
            AddonLoader.CheckCompatibility(manifest, serverVersion);
            return null;
        }
        catch (AddonLoadException failed)
        {
            var allowedLicense = AddonLicenses.Allowed.First();
            if (Fails(manifest with { MinServerVersion = null, License = allowedLicense }, serverVersion))
                return (AddonInstallErrors.IncompatibleReasons.Contract, failed.Message);
            if (Fails(manifest with { License = allowedLicense }, serverVersion))
                return (AddonInstallErrors.IncompatibleReasons.ServerVersion, failed.Message);
            return (AddonInstallErrors.IncompatibleReasons.License, failed.Message);
        }
    }

    private static bool Fails(AddonManifest manifest, string serverVersion)
    {
        try
        {
            AddonLoader.CheckCompatibility(manifest, serverVersion);
            return false;
        }
        catch (AddonLoadException)
        {
            return true;
        }
    }

    private sealed record SignatureState(AddonTrust Trust, string? Fingerprint, string? KeyName);

    /// <summary>Verifies <c>signature.json</c> against the trusted keys of now (D174).</summary>
    private static async Task<AddonOutcome<SignatureState>> VerifyAsync(SnugshelfDbContext db, byte[]? signatureJson, string signedText,
        CancellationToken cancellationToken)
    {
        var rows = await db.AddonPublisherKeys.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var keys = rows.Select(r => PublisherKey.TryParse(r.PublicKey, out var key) ? key : null).OfType<PublisherKey>().ToList();
        return AddonSignature.Verify(signatureJson, signedText, keys) switch
        {
            AddonSignatureSigned signed => new SignatureState(AddonTrust.Signed, signed.Fingerprint,
                rows.FirstOrDefault(r => r.Fingerprint == signed.Fingerprint)?.Name),
            AddonSignatureUntrustedKey untrusted => new SignatureState(AddonTrust.Unsigned, untrusted.Fingerprint, null),
            AddonSignatureNone => new SignatureState(AddonTrust.Unsigned, null, null),
            AddonSignatureInvalid invalid => Problem(StatusCodes.Status400BadRequest, AddonInstallErrors.SignatureInvalid,
                $"signature.json is invalid ({invalid.Reason})."),
            var other => throw new InvalidOperationException($"Unknown signature result {other.GetType().Name}."),
        };
    }

    private sealed record VersionDecision(AddonInstallKind Kind);

    /// <summary>The version rule of ADDONS.md 7.3 (work package scope item 5) against the row of now.</summary>
    private AddonOutcome<VersionDecision> VersionRule(AddonState? row, string version)
    {
        if (row is null)
            return new VersionDecision(AddonInstallKind.New);
        if (row.RemovePending)
            return Problem(StatusCodes.Status409Conflict, AddonInstallErrors.RemovePending, $"The addon {row.AddonId} is removed at the next start.");
        if (!Directory.Exists(VersionFolder(row.AddonId, row.InstalledVersion)))
            return new VersionDecision(AddonInstallKind.Reinstall);
        if (row.Status == AddonStatus.Failed && string.Equals(row.InstalledVersion, version, StringComparison.Ordinal))
            return new VersionDecision(AddonInstallKind.Repair);
        if (SemanticVersion.TryParse(version, out var offered) && SemanticVersion.TryParse(row.InstalledVersion, out var installed) && offered > installed)
            return new VersionDecision(AddonInstallKind.Pending);
        return Problem(StatusCodes.Status409Conflict, AddonInstallErrors.VersionNotNewer,
            $"Version {version} is not newer than the installed version {row.InstalledVersion}.");
    }

    public async Task<AddonOutcome<AddonCommitted>> CommitAsync(string token, bool confirmUnsigned, Guid? userId, CancellationToken cancellationToken)
    {
        if (_inspections.Find(token, time.GetUtcNow()) is not { } found)
            return InspectionNotFound();
        var addonId = found.Inspection.AddonId;
        await using var backup = await locks.TryAcquireAsync(JobLockKeys.Backup, cancellationToken).ConfigureAwait(false);
        if (backup is null)
            return Problem(StatusCodes.Status409Conflict, AddonErrors.ServerBusy, "A backup is running; install after it finished.");
        await using var install = await locks.TryAcquireAsync(JobLockKeys.AddonInstall(addonId), cancellationToken).ConfigureAwait(false);
        if (install is null)
            return Busy(addonId);
        var staged = _inspections.Hold(token, time.GetUtcNow());
        if (staged is null)
            return _inspections.Find(token, time.GetUtcNow()) is null ? InspectionNotFound() : Busy(addonId);
        var committed = false;
        try
        {
            var outcome = await CommitHeldAsync(staged, confirmUnsigned, userId, cancellationToken).ConfigureAwait(false);
            committed = outcome.Value is not null;
            return outcome;
        }
        finally
        {
            if (committed)
            {
                _inspections.Remove(staged);
                DeleteFolder(staged.Folder);
            }
            else
            {
                _inspections.Release(staged);
            }
        }
    }

    private async Task<AddonOutcome<AddonCommitted>> CommitHeldAsync(StagedInspection staged, bool confirmUnsigned, Guid? userId,
        CancellationToken cancellationToken)
    {
        var inspection = staged.Inspection;
        var content = Path.Combine(staged.Folder, ContentFolder);
        AddonContent digest;
        try
        {
            digest = await AddonContentDigest.FromFolderAsync(content, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidDataException or DirectoryNotFoundException)
        {
            return StagedChanged();
        }
        if (!string.Equals(digest.Digest, inspection.ContentDigest, StringComparison.Ordinal))
            return StagedChanged();
        var manifest = AddonManifestParser.ReadForInstall(content);

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var signaturePath = Path.Combine(content, AddonContentDigest.SignatureFile);
        var signatureJson = File.Exists(signaturePath) ? await File.ReadAllBytesAsync(signaturePath, cancellationToken).ConfigureAwait(false) : null;
        var verified = await VerifyAsync(db, signatureJson, digest.SignedText, cancellationToken).ConfigureAwait(false);
        if (verified.Problem is { } signatureProblem)
            return signatureProblem;
        var trust = verified.Value!;

        var row = await db.AddonStates.SingleOrDefaultAsync(a => a.AddonId == inspection.AddonId, cancellationToken).ConfigureAwait(false);
        var rule = VersionRule(row, inspection.Version);
        if (rule.Problem is { } versionProblem)
            return versionProblem;
        var kind = rule.Value!.Kind;

        var unsigned = trust.Trust == AddonTrust.Unsigned;
        if (unsigned && !confirmUnsigned && inspection.PackageSource != AddonPackageSource.Volume)
            return Problem(StatusCodes.Status400BadRequest, AddonInstallErrors.UnsignedNeedsConfirmation,
                trust.Fingerprint is null ? "The package is unsigned; confirm the install." : $"The package is signed by the unknown key {trust.Fingerprint}; confirm the install.");
        var confirmed = !unsigned || confirmUnsigned;
        var fingerprint = unsigned ? null : trust.Fingerprint;
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());

        var previousVersion = row?.InstalledVersion;
        row = Apply(db, row, manifest, kind, digest.Digest, fingerprint, unsigned, confirmed, userId, now);
        var audit = new JsonObject
        {
            ["addonId"] = inspection.AddonId,
            ["version"] = inspection.Version,
            ["source"] = JsonNamingPolicy.CamelCase.ConvertName(inspection.PackageSource.ToString()),
            ["sourceLabel"] = inspection.SourceLabel,
            ["trust"] = JsonNamingPolicy.CamelCase.ConvertName(trust.Trust.ToString()),
            ["fingerprint"] = trust.Fingerprint,
            ["kind"] = JsonNamingPolicy.CamelCase.ConvertName(kind.ToString()),
        };
        if (kind == AddonInstallKind.Pending)
            audit["previousVersion"] = previousVersion;
        SecurityAuditService.Add(db, new SecurityAuditEntry(kind == AddonInstallKind.Pending ? SecurityAuditKind.AddonUpdated : SecurityAuditKind.AddonInstalled,
            audit, ActorId: userId), now);

        await seam.BeforeSwitchAsync(inspection.AddonId, cancellationToken).ConfigureAwait(false);
        var switched = Switch(staged, content, inspection.AddonId, inspection.Version);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            switched.Undo();
            if (e is DbUpdateConcurrencyException)
                return Busy(inspection.AddonId);
            throw;
        }
        switched.Done();
        LogCommitted(logger, inspection.AddonId, inspection.Version, kind);
        return new AddonCommitted(inspection.AddonId, inspection.Version, kind, trust.Trust, trust.Fingerprint, !confirmed);
    }

    /// <summary>Writes the row for the branch of the version rule.</summary>
    private static AddonState Apply(SnugshelfDbContext db, AddonState? row, AddonManifest manifest, AddonInstallKind kind, string digest,
        string? fingerprint, bool unsigned, bool confirmed, Guid? userId, DateTimeOffset now)
    {
        if (kind == AddonInstallKind.Pending)
        {
            row!.PendingVersion = manifest.Version;
            row.PendingContentDigest = digest;
            row.PendingPublisherKey = fingerprint;
            row.PendingUnsignedConfirmed = unsigned && confirmed;
            row.PendingAttempts = 0;
            row.UpdatedAt = now;
            return row;
        }
        if (row is null)
        {
            row = new AddonState { AddonId = manifest.Id, InstalledVersion = manifest.Version, Enabled = true, CreatedAt = now };
            db.AddonStates.Add(row);
        }
        row.InstalledVersion = manifest.Version;
        row.Status = confirmed ? AddonStatus.Installed : AddonStatus.AwaitingConfirmation;
        row.Reason = null;
        row.TrustedPublisherKey = fingerprint;
        row.ContentDigest = digest;
        row.UnsignedConfirmed = unsigned && confirmed;
        row.PendingVersion = null;
        row.PendingContentDigest = null;
        row.PendingPublisherKey = null;
        row.PendingUnsignedConfirmed = false;
        row.PendingAttempts = 0;
        row.Contributes = manifest.ContributesJson();
        row.Names = JsonSerializer.Serialize(manifest.Names);
        row.Publisher = manifest.Publisher;
        row.License = manifest.License;
        row.InstalledByUserId = userId;
        row.UpdatedAt = now;
        return row;
    }

    /// <summary>
    /// Moves the staged folder to <c>/config/addons/&lt;id&gt;/&lt;version&gt;/</c>; a folder there already (a repair, the
    /// same pending version again) goes to <c>.staging/&lt;token&gt;-old</c> first and is deleted once the row is written.
    /// </summary>
    private SwitchedFolders Switch(StagedInspection staged, string content, string addonId, string version)
    {
        var addonFolder = Path.Combine(AddonLoader.AddonsRoot(settings), addonId);
        var createdAddonFolder = !Directory.Exists(addonFolder);
        Directory.CreateDirectory(addonFolder);
        var target = VersionFolder(addonId, version);
        string? old = null;
        if (Directory.Exists(target))
        {
            old = staged.Folder + "-old";
            DeleteFolder(old);
            Directory.Move(target, old);
        }
        try
        {
            Directory.Move(content, target);
        }
        catch
        {
            if (old is not null)
                Directory.Move(old, target);
            throw;
        }
        return new SwitchedFolders(content, target, old, createdAddonFolder ? addonFolder : null);
    }

    private sealed class SwitchedFolders(string content, string target, string? old, string? createdAddonFolder)
    {
        public void Undo()
        {
            Directory.Move(target, content);
            if (old is not null)
                Directory.Move(old, target);
            else if (createdAddonFolder is not null && !Directory.EnumerateFileSystemEntries(createdAddonFolder).Any())
                Directory.Delete(createdAddonFolder);
        }

        public void Done()
        {
            if (old is not null)
                DeleteFolder(old);
        }
    }

    public async Task<AddonOutcome<AddonConfirmed>> ConfirmAsync(string addonId, Guid? userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        if (!AddonManifestParser.IsValidId(addonId))
            return NotFound(addonId);
        await using var held = await locks.TryAcquireAsync(JobLockKeys.AddonInstall(addonId), cancellationToken).ConfigureAwait(false);
        if (held is null)
            return Busy(addonId);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.AddonStates.SingleOrDefaultAsync(a => a.AddonId == addonId, cancellationToken).ConfigureAwait(false);
        if (row is null)
            return NotFound(addonId);
        var trusted = await db.AddonPublisherKeys.AsNoTracking().Select(k => k.Fingerprint).ToListAsync(cancellationToken).ConfigureAwait(false);
        var installedWaits = row.Status == AddonStatus.AwaitingConfirmation;
        var pendingWaits = AddonPendingConfirmation.Waits(row, trusted);
        if (!installedWaits && !pendingWaits)
            return Problem(StatusCodes.Status409Conflict, AddonInstallErrors.NotAwaitingConfirmation, $"The addon {addonId} does not wait for a confirmation.");

        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        string? lost = null;
        if (installedWaits)
        {
            lost = row.TrustedPublisherKey;
            row.TrustedPublisherKey = null;
            row.UnsignedConfirmed = true;
            row.Status = AddonStatus.Installed;
            row.Reason = null;
        }
        string? lostPending = null;
        if (pendingWaits)
        {
            lostPending = row.PendingPublisherKey;
            row.PendingPublisherKey = null;
            row.PendingUnsignedConfirmed = true;
        }
        row.UpdatedAt = now;
        var audit = new JsonObject
        {
            ["addonId"] = addonId,
            ["version"] = installedWaits ? row.InstalledVersion : null,
            ["pendingVersion"] = pendingWaits ? row.PendingVersion : null,
            ["fingerprint"] = lost,
            ["pendingFingerprint"] = lostPending,
        };
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.AddonUnsignedConfirmed, audit, ActorId: userId), now);
        db.AdminNotices.RemoveRange(await db.AdminNotices.Where(n => n.Code == AddonErrors.AwaitingConfirmation && n.Scope == addonId)
            .ToListAsync(cancellationToken).ConfigureAwait(false));
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Busy(addonId);
        }
        return new AddonConfirmed(addonId, installedWaits ? row.InstalledVersion : null, pendingWaits ? row.PendingVersion : null, lost);
    }

    public void ExpireStaging()
    {
        _inspections.Clear();
        var root = StagingRoot(settings);
        if (!Directory.Exists(root))
            return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            if (Directory.Exists(entry))
                Directory.Delete(entry, recursive: true);
            else
                File.Delete(entry);
        }
    }

    private string VersionFolder(string addonId, string version) => Path.Combine(AddonLoader.AddonsRoot(settings), addonId, version);

    private static void DeleteFolders(IEnumerable<string> folders)
    {
        foreach (var folder in folders)
            DeleteFolder(folder);
    }

    private static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    private static AddonProblem Problem(int status, string code, string message, ProblemText? text = null) => new(status, code, message, text);

    private static AddonProblem PackageInvalid(string reason, string message) =>
        new(StatusCodes.Status400BadRequest, AddonInstallErrors.PackageInvalid, message, AddonInstallErrors.PackageInvalidText(reason));

    private static AddonProblem InspectionNotFound() =>
        new(StatusCodes.Status404NotFound, AddonInstallErrors.InspectionNotFound, "The inspection is unknown or expired; inspect the package again.");

    private static AddonProblem StagedChanged() =>
        new(StatusCodes.Status400BadRequest, AddonInstallErrors.HashMismatch, "The staged files changed since the inspection; inspect the package again.");

    private static AddonProblem Busy(string addonId) =>
        new(StatusCodes.Status409Conflict, AddonInstallErrors.Busy, $"Another change to the addon {addonId} is running.");

    private static AddonProblem NotFound(string addonId) =>
        new(StatusCodes.Status404NotFound, AddonErrors.NotFound, $"The addon {addonId} is not installed.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon {AddonId} {Version} committed ({Kind})")]
    private static partial void LogCommitted(ILogger logger, string addonId, string version, AddonInstallKind kind);
}
