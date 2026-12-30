using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Health;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Addons.Abstractions.Themes;
using Snugshelf.Addons.Abstractions.ViewContributions;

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
/// (<see cref="IAddonStore"/>, <see cref="IAddonTransactions"/>, <see cref="IAddonFeedStates"/>, <see cref="IAddonUsers"/>, <see cref="IViewLinks"/>, <see cref="IAddonJobScheduler"/>, <see cref="IAddonLocks"/>, <see cref="IAddonClientEvents"/>,
/// <see cref="IAddonAudit"/>, <see cref="IAddonNotices"/>, <see cref="Settings.IAddonSettings"/>, <see cref="IAddonSecrets"/>,
/// <see cref="IAddonHttpClients"/>, <see cref="IItemQuery"/>, <see cref="ILibraryQuery"/>, <see cref="IItemSections"/>, <see cref="IAddonTexts"/>,
/// <see cref="IAddonNotifications"/>, <see cref="IAddonServices"/>, <see cref="IRequestBackendEvents"/>, <see cref="IMediaManagerEvents"/>,
/// <see cref="TimeProvider"/>, logging).</para>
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

    /// <summary>
    /// A timer like <see cref="AddTimer{THandler}(string, TimeSpan)"/> whose first run comes <paramref name="firstRunAfter"/>
    /// after the start instead of one interval (contract 1.8.0; zero to <paramref name="interval"/>, else the addon is refused).
    /// </summary>
    void AddTimer<THandler>(string name, TimeSpan interval, TimeSpan firstRunAfter)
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

    /// <summary>
    /// Runs as the first step of the user deletion transaction, before any row of the user goes (contract 1.8.0), so stored
    /// data and secrets are still readable. The callback has <see cref="AddonUserDeleting.MaxSeconds"/> seconds and may
    /// return an action that runs in the background once after the commit, never after a rollback; <c>null</c> for none.
    /// <para>Inside the callback write only through the bound services of <see cref="AddonUserDeleting"/>; every other host
    /// service that writes throws as in <see cref="IAddonTransactions"/>. Unlike <see cref="OnStoreUserDeleted"/> a failing
    /// callback does not stop the deletion: its writes are rolled back, the failure is reported and no action runs. While the
    /// addon is not loaded (disabled at the start, failed) the user's rows go without the callback; after a disable at
    /// runtime it is called until the restart.</para>
    /// </summary>
    void OnUserDeleting(Func<AddonUserDeleting, CancellationToken, Task<AddonAfterCommitAction?>> callback);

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
    /// <c>contributes.themeSources</c>. Sources are asked in load order (first-party addons first), then in registration order.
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

    /// <summary>
    /// A named <c>GET</c> endpoint (contract 1.3.0): <paramref name="name"/> follows <see cref="AddonNames.LocalNamePattern"/>
    /// and gives the operation id <c>&lt;addonId&gt;:&lt;name&gt;</c> in the addon's OpenAPI document. Only named endpoints
    /// may appear as <c>source</c>, <c>call</c> or <c>submit</c> URL in the addon's views.
    /// </summary>
    IAddonEndpointBuilder MapGet(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler, string name);

    IAddonEndpointBuilder MapPost(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler, string name);

    IAddonEndpointBuilder MapPut(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler, string name);

    IAddonEndpointBuilder MapDelete(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler, string name);

    /// <summary>
    /// A library type <paramref name="name"/> (contract 1.3.0, <see cref="LibraryTypeRules.NamePattern"/>, not prefixed),
    /// listed in <c>contributes.libraryTypes</c>; every engine of its kinds is listed in <c>contributes.engines</c> and
    /// the translation <c>libraryTypes.&lt;name&gt;</c> exists in <c>en</c>. A name or kind a built-in type or an addon
    /// earlier in load order (first-party addons first, each group in id order) registered (a kind: with a different
    /// descriptor) refuses this addon.
    /// </summary>
    void AddLibraryType<T>(string name)
        where T : class, ILibraryType;

    /// <summary>
    /// A view route <c>addon/&lt;addonId&gt;/&lt;pattern&gt;</c> (literals, <c>{name}</c>, <c>{name:guid}</c>, a last
    /// <c>{*name}</c>), listed in <c>contributes.routes</c> as <paramref name="pattern"/>. Two routes of the same shape refuse the addon.
    /// </summary>
    void AddViewRoute<T>(string pattern)
        where T : class, IViewContributor;

    /// <summary><c>item/{id}</c> for items of <paramref name="kinds"/>, each a kind of this addon's own library types.</summary>
    void AddItemView<T>(params string[] kinds)
        where T : class, IViewContributor;

    /// <summary><c>library/{id}</c> for libraries of <paramref name="libraryType"/>, one of this addon's own library types.</summary>
    void AddLibraryView<T>(string libraryType)
        where T : class, IViewContributor;

    /// <summary>
    /// A tab of libraries of <paramref name="libraryType"/> (one of this addon's own types) at the sub-route
    /// <c>library/{id}/addon/&lt;addonId&gt;/&lt;key&gt;</c>.
    /// </summary>
    void AddLibraryTab<T>(string libraryType, string key)
        where T : class, IViewContributor;

    /// <summary>
    /// A section <paramref name="name"/> in <paramref name="slot"/> (<see cref="ViewSlots"/>), listed in
    /// <c>contributes.slots</c> as <c>"&lt;slot&gt;:&lt;name&gt;"</c>; its section id is <c>&lt;addonId&gt;:&lt;name&gt;</c>.
    /// </summary>
    void AddSlotSection<T>(string slot, string name)
        where T : class, IViewContributor;

    /// <summary>A root navigation entry <c>addon:&lt;addonId&gt;:&lt;key&gt;</c>, listed in <c>contributes.navigation</c>.</summary>
    void AddNavigationEntry<T>(string key)
        where T : class, IViewContributor;

    /// <summary>
    /// A tab of the own settings with key <c>addon:&lt;addonId&gt;:&lt;key&gt;</c> and route
    /// <c>addon/&lt;addonId&gt;/settings/&lt;key&gt;</c>, listed in <c>contributes.settingsTabs</c>.
    /// </summary>
    void AddSettingsTab<T>(string key)
        where T : class, IViewContributor;

    /// <summary>
    /// A notification kind <c>&lt;addonId&gt;:&lt;name&gt;</c>, listed in <c>contributes.notificationKinds</c>, published
    /// through <see cref="IAddonNotifications"/> and displayed through <typeparamref name="T"/>.
    /// </summary>
    void AddNotificationKind<T>(string name)
        where T : class, IAddonNotificationDetails;

    /// <summary>
    /// A metadata provider <paramref name="id"/> (contract 1.4.0, <see cref="ProviderRules.IdPattern"/>, not prefixed),
    /// listed in <c>contributes.metadataProviders</c>, with the translation <c>metadataProviders.&lt;id&gt;</c> in <c>en</c>.
    /// Refused: an id reserved for a first-party addon or registered earlier in load order, <c>file</c>, an identity key of an
    /// earlier provider that this provider does not declare as its own, a malformed kind name, ordering names outside
    /// <see cref="ProviderRules.NamePattern"/>. For a well-formed kind no registered library type provides the provider is
    /// never asked, and the start logs a warning.
    /// </summary>
    void AddMetadataProvider<T>(string id)
        where T : class, IMetadataProvider;

    /// <summary>
    /// A catalogue provider <paramref name="id"/> (contract 1.4.0), listed in <c>contributes.catalogueProviders</c>, with the
    /// translations <c>catalogueProviders.&lt;id&gt;</c>, <c>catalogueLists.&lt;id&gt;.&lt;labelKey&gt;</c> of every list and
    /// <c>catalogueGroups.&lt;id&gt;.&lt;groupKey&gt;</c> of every used group in <c>en</c>. The metadata provider of the same
    /// addon may use the same id; it then shares the identity (external ids, people, collections).
    /// </summary>
    void AddCatalogueProvider<T>(string id)
        where T : class, ICatalogueProvider;

    /// <summary>
    /// A request backend for the service kind <paramref name="kind"/> (contract 1.5.0, <see cref="ServiceRules.KindPattern"/>,
    /// not prefixed), listed in <c>contributes.requestBackends</c>, with the translation <c>requestBackends.&lt;kind&gt;</c> in
    /// <c>en</c>. Refused: a kind registered twice as a request backend by this addon, no or an unknown content kind, an
    /// invalid catalogue provider id. Another addon may register the same kind.
    /// </summary>
    void AddRequestBackend<T>(string kind)
        where T : class, IRequestBackend;

    /// <summary>
    /// A media manager for the service kind <paramref name="kind"/> (contract 1.5.0), listed in <c>contributes.mediaManagers</c>,
    /// with the translation <c>mediaManagers.&lt;kind&gt;</c> in <c>en</c>. Refused: a kind registered twice as a media manager
    /// by this addon, no or an unknown content kind, an action kind outside <see cref="ServiceRules.ActionKindPattern"/> or
    /// declared twice. The request backend of the same addon may use the same kind; its service rows then have both points.
    /// </summary>
    void AddMediaManager<T>(string kind)
        where T : class, IMediaManager;

    /// <summary>
    /// An import source <paramref name="name"/> (contract 1.6.0), stored and addressed as type <c>&lt;addonId&gt;:&lt;name&gt;</c>,
    /// listed in <c>contributes.importSources</c>, with the translation <c>importSources.&lt;name&gt;</c> in <c>en</c>. The name
    /// follows the stricter <see cref="ImportRules.SourceNamePattern"/> (at most 32 characters, not
    /// <see cref="AddonNames.LocalNamePattern"/>). Refused: a name outside the rule or registered twice by this addon.
    /// </summary>
    void AddImportSource<T>(string name)
        where T : class, IImportSource;

    /// <summary>
    /// The watchlists of the import source <paramref name="name"/> of this addon (contract 1.6.0, name rule
    /// <see cref="ImportRules.SourceNamePattern"/>). Refused without <see cref="AddImportSource{T}"/> of the same name.
    /// </summary>
    void AddImportWatchlists<T>(string name)
        where T : class, IImportWatchlists;

    /// <summary>
    /// The account profiles (invitation preset) of the import source <paramref name="name"/> of this addon (contract 1.6.0,
    /// name rule <see cref="ImportRules.SourceNamePattern"/>). Refused without <see cref="AddImportSource{T}"/> of the same name.
    /// </summary>
    void AddImportAccountProfiles<T>(string name)
        where T : class, IImportAccountProfiles;

    /// <summary>
    /// The self-import of the import source <paramref name="name"/> of this addon (contract 1.6.0, name rule
    /// <see cref="ImportRules.SourceNamePattern"/>), reached through <c>/self-import/&lt;addonId&gt;:&lt;name&gt;/...</c>.
    /// Refused without <see cref="AddImportSource{T}"/> of the same name.
    /// </summary>
    void AddImportSelfImport<T>(string name)
        where T : class, IImportSelfImport;

    /// <summary>
    /// The feed source of this addon (contract 1.6.0), at most one per addon, listed in <c>contributes.feedSources</c>, with
    /// the translation <c>feedSources.&lt;name&gt;</c> in <c>en</c>. The name follows the stricter
    /// <see cref="FeedRules.SourceNamePattern"/> (at most 32 characters, not <see cref="AddonNames.LocalNamePattern"/>).
    /// Refused: a name outside the rule, a second feed source, no library types, or a library type that is not a built-in
    /// type, a type of an addon earlier in load order or of this addon, has items or has an own library view (such as the
    /// <c>youtube</c> of the first-party addon <c>snugshelf.youtube</c>).
    /// </summary>
    void AddFeedSource<T>(string name)
        where T : class, IFeedSource;
}
