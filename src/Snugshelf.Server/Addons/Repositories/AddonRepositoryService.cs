using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Api;

namespace Snugshelf.Server.Addons.Repositories;

public sealed record AddonRepositoryView(Guid Id, string Url, string Name, DateTimeOffset? LastCheckedAt, string? LastError, DateTimeOffset CreatedAt);

/// <summary>A publisher key of an index with its fingerprint and whether the admin trusts it.</summary>
public sealed record AddonIndexKeyView(string Id, string PublicKey, string Fingerprint, bool Trusted);

/// <summary>Answer of adding a repository: the row and the index's keys, offered for trust (never trusted here).</summary>
public sealed record AddonRepositoryAdded(AddonRepositoryView Repository, IReadOnlyList<AddonIndexKeyView> Keys);

/// <summary>
/// One index entry: <see cref="IncompatibleReason"/> is null when it fits this server, else <c>contract</c> or
/// <c>server_version</c>; <see cref="KeyFingerprint"/> is the fingerprint of its <c>signatureKey</c>.
/// </summary>
public sealed record AddonRepositoryEntryView(
    string Id,
    string Version,
    string Contract,
    string? MinServerVersion,
    string Url,
    string Sha256,
    long Size,
    string? SignatureKey,
    string? KeyFingerprint,
    bool KeyTrusted,
    bool Compatible,
    string? IncompatibleReason,
    string? InstalledVersion,
    string? PendingVersion);

public sealed record AddonRepositoryEntries(AddonRepositoryView Repository, IReadOnlyList<AddonIndexKeyView> Keys, IReadOnlyList<AddonRepositoryEntryView> Addons);

/// <summary>Where a package of a repository entry comes from: URL, expected hash and size, and the download target.</summary>
public sealed record AddonRepositoryPackage(Guid RepositoryId, string AddonId, string Version, string Url, string Sha256, long Size, AddonDownloadTarget Target);

/// <summary>The addon repositories an admin added (work package scope items 4, 6, 15).</summary>
public interface IAddonRepositoryService
{
    Task<IReadOnlyList<AddonRepositoryView>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Adds an https index URL after a live read of a valid index: 201 with the keys, 400 <c>addon.url_not_allowed</c> or
    /// <c>addon.repository_invalid</c>, 409 <c>addon.repository_exists</c>, 502 <c>addon.download_failed</c>.
    /// </summary>
    Task<AddonOutcome<AddonRepositoryAdded>> AddAsync(string? url, Guid actorId, IPAddress? address, CancellationToken cancellationToken);

    /// <summary>Removes a repository and the update columns and notices pointing to it; 404 <c>addon.repository_not_found</c>.</summary>
    Task<AddonOutcome<bool>> RemoveAsync(Guid repositoryId, Guid actorId, IPAddress? address, CancellationToken cancellationToken);

    /// <summary>The live entries of a repository with compatibility, installed and pending version and key trust.</summary>
    Task<AddonOutcome<AddonRepositoryEntries>> EntriesAsync(Guid repositoryId, CancellationToken cancellationToken);

    /// <summary>The package of one entry; 404 <c>addon.not_found</c> when the live index does not list it.</summary>
    Task<AddonOutcome<AddonRepositoryPackage>> ResolveEntryAsync(Guid repositoryId, string addonId, string version, CancellationToken cancellationToken);
}

/// <summary>
/// Repository rows (<c>AddonRepository</c>): the index is read live at every use and validated against ADDONS.md 7.2;
/// add and remove write the audit kinds <c>AddonRepositoryAdded</c> and <c>AddonRepositoryRemoved</c> in their transaction.
/// </summary>
public sealed class AddonRepositoryService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    AddonIndexReader indexes,
    ISystemInfo system,
    TimeProvider time) : IAddonRepositoryService
{
    private const int MaxAttempts = 3;

    public async Task<IReadOnlyList<AddonRepositoryView>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.AddonRepositories.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Url, StringComparer.Ordinal).Select(View)];
    }

    public async Task<AddonOutcome<AddonRepositoryAdded>> AddAsync(string? url, Guid actorId, IPAddress? address, CancellationToken cancellationToken)
    {
        Uri uri;
        try
        {
            uri = AddonDownloader.ParseHttps(url);
        }
        catch (AddonDownloadException e)
        {
            return AddonProblem.From(e);
        }
        var normalized = uri.AbsoluteUri;
        if (normalized.Length > AddonRepository.MaxUrlLength)
            return new AddonProblem(StatusCodes.Status400BadRequest, AddonInstallErrors.RepositoryInvalid,
                $"The URL is longer than {AddonRepository.MaxUrlLength} characters.");
        if (await ExistsAsync(normalized, cancellationToken).ConfigureAwait(false))
            return Exists();

        var read = await indexes.ReadAsync(normalized, cancellationToken).ConfigureAwait(false);
        if (read.Value is not { } index)
            return read.Problem!;

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var row = new AddonRepository { Url = normalized, Name = index.Name, LastCheckedAt = now, CreatedAt = now, CreatedByUserId = actorId };
        db.AddonRepositories.Add(row);
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.AddonRepositoryAdded,
            new JsonObject { ["repositoryId"] = row.Id.ToString("D"), ["url"] = normalized, ["name"] = index.Name },
            ActorId: actorId, Ip: address?.ToString()), now);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            if (await ExistsAsync(normalized, cancellationToken).ConfigureAwait(false))
                return Exists();
            throw;
        }
        var keys = await KeyViewsAsync(db, index, cancellationToken).ConfigureAwait(false);
        return new AddonRepositoryAdded(View(row), keys);
    }

    public async Task<AddonOutcome<bool>> RemoveAsync(Guid repositoryId, Guid actorId, IPAddress? address, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var row = await db.AddonRepositories.SingleOrDefaultAsync(r => r.Id == repositoryId, cancellationToken).ConfigureAwait(false);
            if (row is null)
                return NotFound();
            var now = time.GetUtcNow();
            var pointing = await db.AddonStates.Where(a => a.UpdateRepositoryId == repositoryId).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var state in pointing)
            {
                state.UpdateVersion = null;
                state.UpdateRepositoryId = null;
                state.UpdatedAt = now;
            }
            db.AddonRepositories.Remove(row);
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.AddonRepositoryRemoved,
                new JsonObject { ["repositoryId"] = row.Id.ToString("D"), ["url"] = row.Url, ["name"] = row.Name },
                ActorId: actorId, Ip: address?.ToString()), now);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await AddonNoticeRows.ClearAsync(db, AddonErrors.UpdateAvailable, [.. pointing.Select(p => p.AddonId)], cancellationToken).ConfigureAwait(false);
                await AddonNoticeRows.ClearAsync(db, AddonErrors.RepositoryUnreachable, [AddonNoticeRows.RepositoryScope(repositoryId)], cancellationToken)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                // The update check or an install changed one of the rows; read them again.
            }
        }
    }

    public async Task<AddonOutcome<AddonRepositoryEntries>> EntriesAsync(Guid repositoryId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.AddonRepositories.AsNoTracking().SingleOrDefaultAsync(r => r.Id == repositoryId, cancellationToken).ConfigureAwait(false);
        if (row is null)
            return NotFound();
        var read = await indexes.ReadAsync(row.Url, cancellationToken).ConfigureAwait(false);
        if (read.Value is not { } index)
            return read.Problem!;

        var keys = await KeyViewsAsync(db, index, cancellationToken).ConfigureAwait(false);
        var ids = index.Addons.Select(e => e.Id).Distinct(StringComparer.Ordinal).ToList();
        var states = await db.AddonStates.AsNoTracking().Where(a => ids.Contains(a.AddonId)).ToDictionaryAsync(a => a.AddonId, cancellationToken)
            .ConfigureAwait(false);
        var serverVersion = system.Get().Version;
        var entries = index.Addons
            .OrderBy(e => e.Id, StringComparer.Ordinal).ThenByDescending(e => e.ParsedVersion)
            .Select(e =>
            {
                var key = e.SignatureKey is { } keyId ? keys.Single(k => k.Id == keyId) : null;
                var reason = AddonEntryCompatibility.Check(e, ContractInfo.Version, serverVersion);
                var state = states.GetValueOrDefault(e.Id);
                return new AddonRepositoryEntryView(e.Id, e.Version, e.Contract, e.MinServerVersion, e.Url.AbsoluteUri, e.Sha256, e.Size,
                    e.SignatureKey, key?.Fingerprint, key?.Trusted ?? false, reason is null, reason, state?.InstalledVersion, state?.PendingVersion);
            })
            .ToList();
        return new AddonRepositoryEntries(View(row), keys, entries);
    }

    public async Task<AddonOutcome<AddonRepositoryPackage>> ResolveEntryAsync(Guid repositoryId, string addonId, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        ArgumentNullException.ThrowIfNull(version);
        string url;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = await db.AddonRepositories.AsNoTracking().SingleOrDefaultAsync(r => r.Id == repositoryId, cancellationToken).ConfigureAwait(false);
            if (row is null)
                return NotFound();
            url = row.Url;
        }
        var read = await indexes.ReadAsync(url, cancellationToken).ConfigureAwait(false);
        if (read.Value is not { } index)
            return read.Problem!;
        var entry = index.Addons.FirstOrDefault(e => e.Id == addonId && e.Version == version);
        if (entry is null)
            return new AddonProblem(StatusCodes.Status404NotFound, AddonErrors.NotFound,
                $"The repository does not list {addonId} {version}.", AddonNoticeRows.EntryNotListedText());
        return Source(repositoryId, new Uri(url), entry);
    }

    internal static AddonRepositoryPackage Source(Guid repositoryId, Uri indexUrl, AddonIndexEntry entry) =>
        new(repositoryId, entry.Id, entry.Version, entry.Url.AbsoluteUri, entry.Sha256, entry.Size, AddonDownloadTarget.ListedBy(indexUrl));

    private static AddonProblem NotFound() =>
        new AddonProblem(StatusCodes.Status404NotFound, AddonInstallErrors.RepositoryNotFound, "The repository does not exist.");

    private static AddonProblem Exists() =>
        new AddonProblem(StatusCodes.Status409Conflict, AddonInstallErrors.RepositoryExists, "A repository with this URL exists already.");

    private async Task<bool> ExistsAsync(string url, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.AddonRepositories.AnyAsync(r => r.Url == url, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<List<AddonIndexKeyView>> KeyViewsAsync(SnugshelfDbContext db, AddonRepositoryIndex index, CancellationToken cancellationToken)
    {
        var fingerprints = index.PublisherKeys.Select(k => k.Key.Fingerprint).ToList();
        var trusted = (await db.AddonPublisherKeys.AsNoTracking().Where(k => fingerprints.Contains(k.Fingerprint)).Select(k => k.Fingerprint)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
        return [.. index.PublisherKeys.Select(k => new AddonIndexKeyView(k.Id, k.Key.PublicKey, k.Key.Fingerprint, trusted.Contains(k.Key.Fingerprint)))];
    }

    private static AddonRepositoryView View(AddonRepository row) => new(row.Id, row.Url, row.Name, row.LastCheckedAt, row.LastError, row.CreatedAt);
}
