using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Health;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.Themes;

namespace Snugshelf.Addons.Abstractions.Building;

/// <summary>
/// What <see cref="IAddon.Configure"/> registers with (ADDONS.md 3). One group of methods per host registry.
/// <para>Every <c>name</c> is local and must match <see cref="AddonNames.LocalNamePattern"/>
/// (<c>^[a-z0-9][a-z0-9-]{0,63}$</c>); the host prefixes it with the addon id (<c>&lt;addonId&gt;:&lt;name&gt;</c>).
/// The host validates every registration after <see cref="IAddon.Configure"/> returns: an invalid name, a collision, a
/// value out of range or a contribution missing from the manifest's <c>contributes</c> refuses the whole addon, and
/// none of its registrations takes effect.</para>
/// <para>Handler types (<c>THandler</c>, <c>T</c>) are added to <see cref="Services"/> by the host and resolved from the
/// addon's own service provider in a scope per call; that provider also resolves the host services of the contract
/// (<see cref="IAddonStore"/>, <see cref="IAddonJobScheduler"/>, <see cref="IAddonLocks"/>, <see cref="IAddonClientEvents"/>,
/// <see cref="IAddonAudit"/>, <see cref="IAddonNotices"/>, <see cref="Settings.IAddonSettings"/>, <see cref="IAddonSecrets"/>,
/// <see cref="IAddonHttpClients"/>, <see cref="IItemQuery"/>, <see cref="ILibraryQuery"/>, <see cref="TimeProvider"/>,
/// logging).</para>
/// </summary>
public interface IAddonBuilder
{
    AddonContext Context { get; }

    /// <summary>The addon's own service collection; never the host's.</summary>
    IServiceCollection Services { get; }

    /// <summary>Job kind <c>&lt;addonId&gt;:&lt;name&gt;</c> run by <typeparamref name="THandler"/>.</summary>
    void AddJob<THandler>(string name)
        where THandler : class, IAddonJobHandler;

    /// <summary>A timer run once per <paramref name="interval"/> (1 minute to 24 hours) on the host's clock.</summary>
    void AddTimer<THandler>(string name, TimeSpan interval)
        where THandler : class, IAddonTimer;

    /// <summary>A lock with a <paramref name="rank"/> from the addon band <see cref="AddonLockKey.MinRank"/>..<see cref="AddonLockKey.MaxRank"/>.</summary>
    AddonLockKey AddLock(string name, int rank);

    /// <summary>
    /// Client event type <c>&lt;addonId&gt;:&lt;name&gt;</c>. <paramref name="rule"/> decides per subscriber and payload
    /// whether the event is sent; a rule that throws counts as <c>false</c>.
    /// </summary>
    void AddClientEvent(string name, Func<AddonSubscriber, JsonElement, bool> rule);

    void OnItemPurged<THandler>()
        where THandler : class, IAddonEventHandler<AddonItemPurged>;

    void OnLibraryDeleted<THandler>()
        where THandler : class, IAddonEventHandler<AddonLibraryDeleted>;

    void OnUserDeleted<THandler>()
        where THandler : class, IAddonEventHandler<AddonUserDeleted>;

    void OnItemIdentityChanged<THandler>()
        where THandler : class, IAddonEventHandler<AddonItemIdentityChanged>;

    /// <summary>Security audit kind <c>&lt;addonId&gt;:&lt;name&gt;</c>, written through <see cref="IAddonAudit"/>.</summary>
    void AddAuditKind(string name);

    /// <summary>A host allowed in <paramref name="directive"/> on the addon's pages (host syntax only, no paths).</summary>
    void AddCspSource(AddonCspDirective directive, string host);

    /// <summary>
    /// Setting <c>Addons:&lt;addonId&gt;:&lt;name&gt;</c> of type <typeparamref name="T"/> (<see cref="string"/>,
    /// <see cref="bool"/>, <see cref="int"/>, <see cref="long"/>, <see cref="double"/>, <see cref="TimeSpan"/>).
    /// <paramref name="validate"/> returns an error text or <c>null</c>; it also checks the default.
    /// </summary>
    void AddSetting<T>(string name, T defaultValue, Func<T, string?>? validate = null);

    /// <summary>Migrates stored data when the manifest's <c>storeSchemaVersion</c> is higher than the stored one.</summary>
    void SetStoreUpgrade<T>()
        where T : class, IAddonStoreUpgrade;

    /// <summary>An extra part of the user's export next to the exported store rows.</summary>
    void AddExportPart<T>()
        where T : class, IAddonExportPart;

    /// <summary>Runs inside the user deletion transaction, after the user-scoped rows are deleted.</summary>
    void OnStoreUserDeleted(Func<AddonUserDeletion, CancellationToken, Task> callback);

    /// <summary>Runs inside each purge batch transaction, after the item-scoped rows are deleted.</summary>
    void OnStoreItemPurge(Func<AddonItemPurge, CancellationToken, Task> callback);

    /// <summary>Runs inside the merge transaction, after the store rows followed the merge policies.</summary>
    void OnStoreItemMerge(Func<AddonItemMerge, CancellationToken, Task> callback);

    /// <summary>
    /// Merge policy for item and user-item keys starting with <paramref name="keyPrefix"/>; the longest matching prefix
    /// wins, keys without one keep the target. <see cref="AddonMergePolicy.Custom"/> needs <paramref name="custom"/>,
    /// the other policies take none.
    /// </summary>
    void SetMergePolicy(string keyPrefix, AddonMergePolicy policy, AddonMergeCallback? custom = null);

    void AddHousekeepingStep<T>()
        where T : class, IAddonHousekeepingStep;

    void AddRestoreFollowUpStep<T>()
        where T : class, IAddonRestoreFollowUpStep;

    void AddStartupStep<T>()
        where T : class, IAddonStartupStep;

    /// <summary>
    /// A home hub with <paramref name="order"/> from the addon band 100..199 and a title per language
    /// (<paramref name="titles"/> needs <c>en</c>, the fallback).
    /// </summary>
    void AddHomeHub<T>(string name, int order, IReadOnlyDictionary<string, string> titles)
        where T : class, IAddonHomeHub;

    void AddHealthCheck<T>(string name)
        where T : class, IAddonHealthCheck;

    /// <summary>Registers a meter and returns its full name <c>&lt;addonId&gt;.&lt;name&gt;</c> for <c>new Meter(...)</c>.</summary>
    string AddMeter(string name);

    /// <summary>
    /// A theme music source <c>&lt;addonId&gt;:&lt;name&gt;</c> for movies and shows (contract 1.1.0), listed in
    /// <c>contributes.themeSources</c>. Sources are asked by addon id, then in registration order, after the built-in ones.
    /// </summary>
    void AddThemeSource<T>(string name)
        where T : class, IThemeSource;

    /// <summary>
    /// <c>GET /api/v1/addons/&lt;addonId&gt;/&lt;pattern&gt;</c>. <paramref name="pattern"/> is relative (route parameters
    /// in braces); a first segment <c>openapi.json</c> or <c>enabled</c> is reserved for the host.
    /// </summary>
    IAddonEndpointBuilder MapGet(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler);

    IAddonEndpointBuilder MapPost(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler);

    IAddonEndpointBuilder MapPut(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler);

    IAddonEndpointBuilder MapDelete(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler);
}
