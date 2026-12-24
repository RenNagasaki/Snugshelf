using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Addons.Api;

/// <summary>Answer of <c>GET /addons</c>: every known addon and whether the server can and should restart.</summary>
/// <param name="RestartAllowed"><c>Server:AllowRestart</c>: <c>POST /admin/restart</c> is available.</param>
/// <param name="RestartPending">Any addon's <see cref="AddonView.RestartPending"/>: a restart applies a change.</param>
public sealed record AddonListView(bool RestartAllowed, bool RestartPending, IReadOnlyList<AddonView> Addons);

/// <summary>
/// One <c>AddonState</c> row with its manifest: from the loaded addon, else read from its installed folder; an addon
/// whose manifest cannot be read has no <c>source</c>, <c>contract</c> and empty <c>contributes</c>.
/// </summary>
/// <param name="Version">The installed version.</param>
/// <param name="Reason">Why the addon failed or is missing.</param>
/// <param name="Enabled">The stored value; it takes effect at the next start.</param>
/// <param name="RestartPending">
/// The next start changes this addon: <see cref="Enabled"/> differs from the value this start loaded with, the status
/// is <c>installed</c>, a confirmed pending version of an enabled addon waits, or the removal is pending.
/// </param>
/// <param name="Names">Display name by language (<c>en</c> always present once the addon loaded).</param>
/// <param name="Contributes">The manifest's <c>contributes</c> by key.</param>
/// <param name="Contract">The manifest's contract range, for example <c>&gt;=1.0 &lt;2</c>.</param>
/// <param name="CspSources">The manifest's CSP sources (<c>"img-src images.example.org"</c>); shown, not applied.</param>
/// <param name="Engines">The manifest's <c>contributes.engines</c>.</param>
/// <param name="Meters">Registered meter names (<c>&lt;addonId&gt;.&lt;name&gt;</c>) of a loaded addon.</param>
/// <param name="Trust">Trust of the installed version: <c>signed</c> by the key <see cref="KeyFingerprint"/>, else <c>unsigned</c>.</param>
/// <param name="KeyFingerprint">The fingerprint of the key that signed the installed version.</param>
/// <param name="PendingVersion">The version installed at the next start, if any.</param>
/// <param name="PendingTrust">Trust of the pending version; null without one.</param>
/// <param name="PendingAwaitingConfirmation">
/// The pending version waits for <c>POST /addons/{id}/confirm</c>: unsigned and not confirmed, or its key is no longer trusted.
/// </param>
/// <param name="RemovePending">The addon is removed at the next start (undo with <c>DELETE /addons/{id}/removal</c>).</param>
/// <param name="Update">The newer version the update check found, if any.</param>
public sealed record AddonView(
    string Id,
    string Version,
    AddonStatus Status,
    string? Reason,
    bool Enabled,
    bool RestartPending,
    IReadOnlyDictionary<string, string> Names,
    string? Publisher,
    string? License,
    string? Source,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Contributes,
    string? Contract,
    IReadOnlyList<string> CspSources,
    IReadOnlyList<string> Engines,
    IReadOnlyList<string> Meters,
    AddonTrust Trust,
    string? KeyFingerprint,
    string? PendingVersion,
    AddonTrust? PendingTrust,
    bool PendingAwaitingConfirmation,
    bool RemovePending,
    AddonUpdateView? Update);

/// <summary>A newer version of an addon in a repository (<c>POST /addons/{id}/update</c> inspects it).</summary>
public sealed record AddonUpdateView(string Version, Guid RepositoryId);

/// <summary>Body of <c>PUT /addons/{id}/enabled</c>.</summary>
public sealed record SetAddonEnabledRequest(bool? Enabled);

/// <summary>The admin API of the addons (work package scope items 6, 12 and 15).</summary>
public interface IAddonAdminService
{
    Task<AddonListView> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stores <paramref name="enabled"/> for the next start under the lock <c>addon-install:{id}</c>: 404
    /// <c>addon.not_found</c>, 409 <c>addon.busy</c> while the lock is taken or the row changed meanwhile.
    /// </summary>
    Task<AddonOutcome<AddonView>> SetEnabledAsync(string addonId, bool enabled, Guid actorId, IPAddress? address, CancellationToken cancellationToken);

    /// <summary>
    /// Marks the addon for removal at the next start and drops its pending version (audit <c>AddonRemoved</c>): 404
    /// <c>addon.not_found</c>, 409 <c>addon.remove_pending</c> when marked already, 409 <c>addon.busy</c>.
    /// </summary>
    Task<AddonOutcome<AddonView>> RemoveAsync(string addonId, Guid actorId, IPAddress? address, CancellationToken cancellationToken);

    /// <summary>Undoes a pending removal: 404 <c>addon.not_found</c>, 409 <c>addon.not_remove_pending</c>, 409 <c>addon.busy</c>.</summary>
    Task<AddonOutcome<AddonView>> UndoRemovalAsync(string addonId, CancellationToken cancellationToken);
}

/// <summary>
/// Lists the <c>AddonState</c> rows with the loaded addons of this start and changes <c>Enabled</c> and
/// <c>RemovePending</c>, each under the lock <c>addon-install:{id}</c> (work package scope item 7). A change takes effect
/// at the next start (<c>restartPending</c>). A switch of <c>Enabled</c> writes the audit entry <c>AddonEnabled</c> or
/// <c>AddonDisabled</c> in the same transaction (an unchanged value writes nothing) and publishes <c>addons-changed</c>
/// after the commit: the view contributions of a loaded addon follow at once (D168 (5)).
/// </summary>
public sealed class AddonAdminService(
    AddonRegistry registry,
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    SnugshelfSettings settings,
    IEventBus events,
    TimeProvider time) : IAddonAdminService
{
    public async Task<AddonListView> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.AddonStates.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var trusted = await TrustedAsync(db, cancellationToken).ConfigureAwait(false);
        var views = rows.OrderBy(r => r.AddonId, StringComparer.Ordinal).Select(r => View(r, trusted)).ToList();
        return new AddonListView(settings.Server.AllowRestart, views.Any(v => v.RestartPending), views);
    }

    public Task<AddonOutcome<AddonView>> SetEnabledAsync(string addonId, bool enabled, Guid actorId, IPAddress? address,
        CancellationToken cancellationToken) =>
        ChangeAsync(addonId, (db, row, now) =>
        {
            if (row.Enabled == enabled)
                return Change.None;
            row.Enabled = enabled;
            var kind = enabled ? SecurityAuditKind.AddonEnabled : SecurityAuditKind.AddonDisabled;
            SecurityAuditService.Add(db, new SecurityAuditEntry(kind, new JsonObject { ["addonId"] = addonId }, ActorId: actorId, Ip: address?.ToString()), now);
            return Change.Then(() => events.Publish(new AddonsChangedEvent(addonId, enabled)));
        }, cancellationToken);

    public Task<AddonOutcome<AddonView>> RemoveAsync(string addonId, Guid actorId, IPAddress? address, CancellationToken cancellationToken) =>
        ChangeAsync(addonId, (db, row, now) =>
        {
            if (row.RemovePending)
                return Change.Refused(new AddonProblem(StatusCodes.Status409Conflict, AddonInstallErrors.RemovePending,
                    $"The addon {addonId} is removed at the next start already."));
            var audit = new JsonObject { ["addonId"] = addonId, ["version"] = row.InstalledVersion, ["pendingVersion"] = row.PendingVersion };
            row.RemovePending = true;
            row.PendingVersion = null;
            row.PendingContentDigest = null;
            row.PendingPublisherKey = null;
            row.PendingUnsignedConfirmed = false;
            row.PendingAttempts = 0;
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.AddonRemoved, audit, ActorId: actorId, Ip: address?.ToString()), now);
            return Change.Then(() => { });
        }, cancellationToken);

    public Task<AddonOutcome<AddonView>> UndoRemovalAsync(string addonId, CancellationToken cancellationToken) =>
        ChangeAsync(addonId, (_, row, _) =>
        {
            if (!row.RemovePending)
                return Change.Refused(new AddonProblem(StatusCodes.Status409Conflict, AddonInstallErrors.NotRemovePending,
                    $"The addon {addonId} is not marked for removal."));
            row.RemovePending = false;
            return Change.Then(() => { });
        }, cancellationToken);

    /// <summary>A row change: refused, nothing to save, or saved with <see cref="After"/> run after the commit.</summary>
    private sealed record Change(AddonProblem? Problem, Action? After)
    {
        public static Change None { get; } = new(null, null);

        public static Change Refused(AddonProblem problem) => new(problem, null);

        public static Change Then(Action after) => new(null, after);
    }

    /// <summary>Runs <paramref name="change"/> on the row under <c>addon-install:{id}</c> and saves it.</summary>
    private async Task<AddonOutcome<AddonView>> ChangeAsync(string addonId,
        Func<SnugshelfDbContext, AddonState, DateTimeOffset, Change> change, CancellationToken cancellationToken)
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
        var now = time.GetUtcNow();
        var changed = change(db, row, now);
        if (changed.Problem is { } problem)
            return problem;
        if (changed.After is { } after)
        {
            row.UpdatedAt = now;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                // The loader, the update check or the pre-load changed the row since it was read (WP 7: a stale row is busy).
                return Busy(addonId);
            }
            after();
        }
        return View(row, await TrustedAsync(db, cancellationToken).ConfigureAwait(false));
    }

    private static AddonProblem NotFound(string addonId) =>
        new(StatusCodes.Status404NotFound, AddonErrors.NotFound, $"The addon {addonId} is not installed.", ProblemText.Of("problems.addon.not_found"));

    private static AddonProblem Busy(string addonId) =>
        new(StatusCodes.Status409Conflict, AddonInstallErrors.Busy, $"Another change to the addon {addonId} is running.");

    private static async Task<HashSet<string>> TrustedAsync(SnugshelfDbContext db, CancellationToken cancellationToken) =>
        (await db.AddonPublisherKeys.AsNoTracking().Select(k => k.Fingerprint).ToListAsync(cancellationToken).ConfigureAwait(false))
        .ToHashSet(StringComparer.Ordinal);

    private AddonView View(AddonState row, IReadOnlySet<string> trusted)
    {
        var loaded = registry.Find(row.AddonId);
        var manifest = loaded?.Manifest ?? InstalledManifest(row);
        var enabledChanged = registry.EnabledAtStart.TryGetValue(row.AddonId, out var atStart) ? atStart != row.Enabled : row.Enabled;
        var pendingWaits = AddonPendingConfirmation.Waits(row, trusted);
        var pendingConfirmed = row.PendingVersion is not null && !pendingWaits;
        var restartPending = enabledChanged || row.Status == AddonStatus.Installed || row.RemovePending || (pendingConfirmed && row.Enabled);
        return new AddonView(
            row.AddonId,
            row.InstalledVersion,
            row.Status,
            row.Reason,
            row.Enabled,
            restartPending,
            Names(row.Names) ?? manifest?.Names ?? new Dictionary<string, string>(),
            row.Publisher,
            row.License,
            manifest?.Source,
            manifest?.Contributes ?? new Dictionary<string, IReadOnlyList<string>>(),
            manifest?.Contract,
            loaded is null ? manifest?.Contributed(AddonContributes.Csp) ?? [] : [.. loaded.Contributions.CspSources.Select(c => c.ToString())],
            manifest?.Contributed(AddonContributes.Engines) ?? [],
            loaded?.MeterNames ?? [],
            row.TrustedPublisherKey is null ? AddonTrust.Unsigned : AddonTrust.Signed,
            row.TrustedPublisherKey,
            row.PendingVersion,
            row.PendingVersion is null ? null : row.PendingPublisherKey is null ? AddonTrust.Unsigned : AddonTrust.Signed,
            pendingWaits,
            row.RemovePending,
            row.UpdateVersion is { } update && row.UpdateRepositoryId is { } repository ? new AddonUpdateView(update, repository) : null);
    }
    private AddonManifest? InstalledManifest(AddonState row)
    {
        var folder = Path.Combine(AddonLoader.AddonsRoot(settings), row.AddonId, row.InstalledVersion);
        if (!Directory.Exists(folder))
            return null;
        try
        {
            return AddonManifestParser.Read(folder, row.AddonId, row.InstalledVersion);
        }
        catch (Exception e) when (e is AddonManifestException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Dictionary<string, string>? Names(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
