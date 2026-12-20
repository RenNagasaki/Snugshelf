using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Addons.Api;

/// <summary>Answer of <c>GET /addons</c>: every known addon and whether the server can and should restart.</summary>
/// <param name="RestartAllowed"><c>Server:AllowRestart</c>: <c>POST /admin/restart</c> is available.</param>
/// <param name="RestartPending">An <c>Enabled</c> value changed since this start; it takes effect after a restart.</param>
public sealed record AddonListView(bool RestartAllowed, bool RestartPending, IReadOnlyList<AddonView> Addons);

/// <summary>
/// One <c>AddonState</c> row with its manifest: from the loaded addon, else read from its installed folder; an addon
/// whose manifest cannot be read has no <c>source</c>, <c>contract</c> and empty <c>contributes</c>.
/// </summary>
/// <param name="Version">The installed version.</param>
/// <param name="Reason">Why the addon failed or is missing.</param>
/// <param name="Enabled">The stored value; it takes effect at the next start.</param>
/// <param name="RestartPending"><see cref="Enabled"/> differs from the value this start loaded with.</param>
/// <param name="Names">Display name by language (<c>en</c> always present once the addon loaded).</param>
/// <param name="Contributes">The manifest's <c>contributes</c> by key.</param>
/// <param name="Contract">The manifest's contract range, for example <c>&gt;=1.0 &lt;2</c>.</param>
/// <param name="CspSources">The manifest's CSP sources (<c>"img-src images.example.org"</c>); shown, not applied.</param>
/// <param name="Engines">The manifest's <c>contributes.engines</c>.</param>
/// <param name="Meters">Registered meter names (<c>&lt;addonId&gt;.&lt;name&gt;</c>) of a loaded addon.</param>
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
    IReadOnlyList<string> Meters);

/// <summary>Body of <c>PUT /addons/{id}/enabled</c>.</summary>
public sealed record SetAddonEnabledRequest(bool? Enabled);

/// <summary>The admin API of the addons (work package scope item 6).</summary>
public interface IAddonAdminService
{
    Task<AddonListView> ListAsync(CancellationToken cancellationToken);

    /// <summary>Stores <paramref name="enabled"/> for the next start; <c>null</c> when the id is unknown.</summary>
    Task<AddonView?> SetEnabledAsync(string addonId, bool enabled, Guid actorId, IPAddress? address, CancellationToken cancellationToken);
}

/// <summary>
/// Lists the <c>AddonState</c> rows with the loaded addons of this start and switches <c>Enabled</c>. A switch takes
/// effect at the next start (<c>restartPending</c> against the loader's start snapshot) and writes the audit entry
/// <c>AddonEnabled</c> or <c>AddonDisabled</c> in the same transaction; an unchanged value writes nothing. A change
/// publishes <c>addons-changed</c> after the commit: the view contributions of a loaded addon follow at once (D168 (5)).
/// </summary>
public sealed class AddonAdminService(
    AddonRegistry registry,
    IDbContextFactory<SnugshelfDbContext> contexts,
    SnugshelfSettings settings,
    IEventBus events,
    TimeProvider time) : IAddonAdminService
{
    private const int MaxAttempts = 3;

    public async Task<AddonListView> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.AddonStates.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var views = rows.OrderBy(r => r.AddonId, StringComparer.Ordinal).Select(View).ToList();
        return new AddonListView(settings.Server.AllowRestart, views.Any(v => v.RestartPending), views);
    }

    public async Task<AddonView?> SetEnabledAsync(string addonId, bool enabled, Guid actorId, IPAddress? address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await db.AddonStates.SingleOrDefaultAsync(a => a.AddonId == addonId, cancellationToken).ConfigureAwait(false);
            if (row is null)
                return null;
            if (row.Enabled == enabled)
                return View(row);
            var now = time.GetUtcNow();
            row.Enabled = enabled;
            row.UpdatedAt = now;
            var kind = enabled ? SecurityAuditKind.AddonEnabled : SecurityAuditKind.AddonDisabled;
            SecurityAuditService.Add(db, new SecurityAuditEntry(kind, new JsonObject { ["addonId"] = addonId }, ActorId: actorId, Ip: address?.ToString()), now);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                events.Publish(new AddonsChangedEvent(addonId, enabled));
                return View(row);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                // The loader or another admin changed the row; read it again.
            }
        }
    }

    private AddonView View(AddonState row)
    {
        var loaded = registry.Find(row.AddonId);
        var manifest = loaded?.Manifest ?? InstalledManifest(row);
        var pending = registry.EnabledAtStart.TryGetValue(row.AddonId, out var atStart) ? atStart != row.Enabled : row.Enabled;
        return new AddonView(
            row.AddonId,
            row.InstalledVersion,
            row.Status,
            row.Reason,
            row.Enabled,
            pending,
            Names(row.Names) ?? manifest?.Names ?? new Dictionary<string, string>(),
            row.Publisher,
            row.License,
            manifest?.Source,
            manifest?.Contributes ?? new Dictionary<string, IReadOnlyList<string>>(),
            manifest?.Contract,
            loaded is null ? manifest?.Contributed(AddonContributes.Csp) ?? [] : [.. loaded.Contributions.CspSources.Select(c => c.ToString())],
            manifest?.Contributed(AddonContributes.Engines) ?? [],
            loaded?.MeterNames ?? []);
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
