using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Addons.Repositories;

public sealed record AddonPublisherKeyView(string Fingerprint, string PublicKey, string? Name, DateTimeOffset TrustedAt, Guid? TrustedByUserId);

/// <summary>The trusted publisher keys (work package scope items 3, 4, 15).</summary>
public interface IAddonPublisherKeyService
{
    Task<IReadOnlyList<AddonPublisherKeyView>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Trusts a base64 Ed25519 SubjectPublicKeyInfo: 201, 400 <c>addon.key_invalid</c> (also a name longer than 200
    /// characters), 409 <c>addon.key_exists</c>.
    /// </summary>
    Task<AddonOutcome<AddonPublisherKeyView>> TrustAsync(string? publicKey, string? name, Guid actorId, IPAddress? address, CancellationToken cancellationToken);

    /// <summary>Ends the trust in a key; 404 <c>addon.key_not_found</c>.</summary>
    Task<AddonOutcome<bool>> UntrustAsync(string? fingerprint, Guid actorId, IPAddress? address, CancellationToken cancellationToken);
}

/// <summary>
/// Rows of <c>AddonPublisherKey</c>: only trusted keys have one. Trust and untrust write <c>AddonPublisherTrusted</c> and
/// <c>AddonPublisherUntrusted</c> (detail <c>fingerprint</c>, <c>name</c>) in their transaction. An addon signed by an
/// untrusted key is refused at its next start (the loader's check), not here.
/// </summary>
public sealed class AddonPublisherKeyService(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time) : IAddonPublisherKeyService
{
    public async Task<IReadOnlyList<AddonPublisherKeyView>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.AddonPublisherKeys.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(k => k.Name ?? "", StringComparer.Ordinal).ThenBy(k => k.Fingerprint, StringComparer.Ordinal).Select(View)];
    }

    public async Task<AddonOutcome<AddonPublisherKeyView>> TrustAsync(string? publicKey, string? name, Guid actorId, IPAddress? address,
        CancellationToken cancellationToken)
    {
        if (!PublisherKey.TryParse(publicKey, out var key))
            return new AddonProblem(StatusCodes.Status400BadRequest, AddonInstallErrors.KeyInvalid,
                "The key is not a base64 Ed25519 SubjectPublicKeyInfo.");
        var label = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (label is { Length: > AddonPublisherKey.MaxNameLength })
            return new AddonProblem(StatusCodes.Status400BadRequest, AddonInstallErrors.KeyInvalid,
                $"The key name is longer than {AddonPublisherKey.MaxNameLength} characters.",
                ProblemText.Of("problems.addon.key_invalid.name", ("limit", AddonPublisherKey.MaxNameLength)));
        if (await ExistsAsync(key.Fingerprint, cancellationToken).ConfigureAwait(false))
            return Exists();

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var row = new AddonPublisherKey { Fingerprint = key.Fingerprint, PublicKey = key.PublicKey, Name = label, TrustedAt = now, TrustedByUserId = actorId };
        db.AddonPublisherKeys.Add(row);
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.AddonPublisherTrusted,
            new JsonObject { ["fingerprint"] = key.Fingerprint, ["name"] = label }, ActorId: actorId, Ip: address?.ToString()), now);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            if (await ExistsAsync(key.Fingerprint, cancellationToken).ConfigureAwait(false))
                return Exists();
            throw;
        }
        return View(row);
    }

    public async Task<AddonOutcome<bool>> UntrustAsync(string? fingerprint, Guid actorId, IPAddress? address, CancellationToken cancellationToken)
    {
        var normalized = fingerprint?.Trim().ToLowerInvariant();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = normalized is { Length: AddonPublisherKey.FingerprintLength }
            ? await db.AddonPublisherKeys.SingleOrDefaultAsync(k => k.Fingerprint == normalized, cancellationToken).ConfigureAwait(false)
            : null;
        if (row is null)
            return new AddonProblem(StatusCodes.Status404NotFound, AddonInstallErrors.KeyNotFound, "No trusted key has this fingerprint.");
        db.AddonPublisherKeys.Remove(row);
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.AddonPublisherUntrusted,
            new JsonObject { ["fingerprint"] = row.Fingerprint, ["name"] = row.Name }, ActorId: actorId, Ip: address?.ToString()), time.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new AddonProblem(StatusCodes.Status404NotFound, AddonInstallErrors.KeyNotFound, "No trusted key has this fingerprint.");
        }
        return true;
    }

    private static AddonOutcome<AddonPublisherKeyView> Exists() =>
        new AddonProblem(StatusCodes.Status409Conflict, AddonInstallErrors.KeyExists, "The key is trusted already.");

    private async Task<bool> ExistsAsync(string fingerprint, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.AddonPublisherKeys.AnyAsync(k => k.Fingerprint == fingerprint, cancellationToken).ConfigureAwait(false);
    }

    private static AddonPublisherKeyView View(AddonPublisherKey row) => new(row.Fingerprint, row.PublicKey, row.Name, row.TrustedAt, row.TrustedByUserId);
}
