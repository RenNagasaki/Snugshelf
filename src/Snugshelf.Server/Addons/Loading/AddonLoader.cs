using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Api;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>Start step 8a: loads the installed addons into the host registries.</summary>
public interface IAddonLoader
{
    Task LoadAsync(CancellationToken cancellationToken);
}

/// <summary>A load check failed; <see cref="Exception.Message"/> is the readable reason stored in <c>AddonState.Reason</c>.</summary>
public sealed class AddonLoadException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>
/// Start step 8a (ADDONS.md 4.2, work package scope item 3), after the keys and before the restore follow-up: every
/// <c>AddonState</c> row in id order becomes <c>disabled</c>, <c>missing</c>, <c>failed</c> (with reason and notice
/// <c>addon.load_failed</c>) or <c>loaded</c>. The checks run in a fixed order; an addon is committed to the registries
/// only after all of them passed, so a failed addon leaves nothing registered. A folder without a row raises
/// <c>addon.folder_without_state</c>.
/// </summary>
public sealed partial class AddonLoader(
    AddonRegistry registry,
    IAddonServiceProviderFactory providers,
    IAddonSignatureCheck signatures,
    AddonStoreUpgradeRunner upgrades,
    AddonEventDispatcher events,
    IDbContextFactory<SnugshelfDbContext> contexts,
    IAdminNotices notices,
    ISystemInfo system,
    IConfiguration configuration,
    SnugshelfSettings settings,
    ILoggerFactory loggerFactory,
    TimeProvider time,
    IEnumerable<IBuiltInLibraryTypes> builtInLibraryTypes,
    IEnumerable<IBuiltInViewKeys> builtInViewKeys,
    IEnumerable<IBuiltInProviderIds> builtInProviderIds,
    IEnumerable<BuiltInLibraryView> builtInLibraryViews,
    ILogger<AddonLoader> logger) : IAddonLoader
{
    public const string FolderName = "addons";

    /// <summary>Folders below the addons folder that are no addon: staged packages of the installation.</summary>
    public const string PackagesFolder = "packages";

    public static string AddonsRoot(SnugshelfSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Path.Combine(settings.Paths.Config, FolderName);
    }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        List<AddonState> rows;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            rows = await db.AddonStates.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        rows = [.. rows.OrderBy(r => r.AddonId, StringComparer.Ordinal)];
        registry.SetEnabledAtStart(rows.ToDictionary(r => r.AddonId, r => r.Enabled, StringComparer.Ordinal));

        var root = AddonsRoot(settings);
        await ReportFoldersWithoutStateAsync(root, rows, cancellationToken).ConfigureAwait(false);

        var resolved = FileSecretResolver.Resolve(configuration, new List<string>());
        var builtIns = new BuiltInContributionNames(builtInLibraryTypes, builtInViewKeys, builtInProviderIds, builtInLibraryViews);
        foreach (var row in rows)
        {
            if (!row.Enabled)
            {
                await StoreAsync(row.AddonId, AddonStatus.Disabled, null, null, cancellationToken).ConfigureAwait(false);
                continue;
            }
            var folder = Path.Combine(root, row.AddonId, row.InstalledVersion);
            if (!Directory.Exists(folder))
            {
                await StoreAsync(row.AddonId, AddonStatus.Missing, $"The folder of version {row.InstalledVersion} is not installed.", null, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }
            LoadedAddon loaded;
            try
            {
                loaded = await LoadOneAsync(row, folder, resolved, new AddonTakenNames(builtIns, registry.Addons), cancellationToken).ConfigureAwait(false);
            }
            catch (AddonLoadException e)
            {
                await FailAsync(row.AddonId, e, cancellationToken).ConfigureAwait(false);
                continue;
            }
            registry.Commit(loaded);
            LogLoaded(logger, row.AddonId, row.InstalledVersion);
            await StoreAsync(row.AddonId, AddonStatus.Loaded, null, loaded.Manifest, cancellationToken).ConfigureAwait(false);
        }
        await RefuseUnknownKeyOwnersAsync(builtIns, cancellationToken).ConfigureAwait(false);
        events.Start();
    }

    private async Task ReportFoldersWithoutStateAsync(string root, List<AddonState> rows, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root))
            return;
        var known = rows.Select(r => r.AddonId).ToHashSet(StringComparer.Ordinal);
        foreach (var name in Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal))
        {
            if (name.StartsWith('.') || name == PackagesFolder || known.Contains(name))
                continue;
            LogFolderWithoutState(logger, name);
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, AddonErrors.FolderWithoutState, name,
                $"The addons folder contains '{name}', which is no installed addon; it is ignored.", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<LoadedAddon> LoadOneAsync(AddonState row, string folder, IConfiguration resolved, AddonTakenNames taken,
        CancellationToken cancellationToken)
    {
        var signature = await signatures.CheckAsync(row.AddonId, folder, cancellationToken).ConfigureAwait(false);
        if (!signature.Confirmed)
            throw new AddonLoadException(signature.Reason ?? "The signature is not confirmed.");

        AddonManifest manifest;
        try
        {
            manifest = AddonManifestParser.Read(folder, row.AddonId, row.InstalledVersion);
        }
        catch (AddonManifestException e)
        {
            throw new AddonLoadException("Invalid manifest: " + e.Reason, e);
        }
        CheckCompatibility(manifest, system.Get().Version);
        if (row.StoreSchemaVersion > manifest.StoreSchemaVersion)
            throw new AddonLoadException($"The stored data has store schema version {row.StoreSchemaVersion}, "
                + $"this version of the addon supports up to {manifest.StoreSchemaVersion}.");
        if (SharedAssemblyCheck.FindNewerReference(folder, manifest.EntryAssembly, SharedAssemblyCheck.HostVersion) is { } newer)
            throw new AddonLoadException(newer);
        AddonTexts texts;
        try
        {
            texts = AddonTexts.Load(folder);
        }
        catch (AddonTextsException e)
        {
            throw new AddonLoadException("Invalid translations: " + e.Message, e);
        }

        AddonLoadContext loadContext;
        try
        {
            loadContext = new AddonLoadContext(manifest.Id, Path.Combine(folder, manifest.EntryAssembly));
        }
        catch (InvalidOperationException e)
        {
            throw new AddonLoadException($"The dependencies of {manifest.EntryAssembly} cannot be resolved: {e.Message}", e);
        }
        ServiceProvider? services = null;
        try
        {
            var addon = CreateEntry(loadContext, manifest);
            var builder = new AddonBuilder(new AddonContext(manifest.Id, manifest.Version, folder, loggerFactory, time));
            try
            {
                addon.Configure(builder);
            }
#pragma warning disable CA1031 // Any exception of Configure refuses only this addon.
            catch (Exception e) when (e is not AddonContributionException)
#pragma warning restore CA1031
            {
                throw new AddonLoadException($"Configure threw {e.GetType().Name}: {e.Message}", e);
            }

            var values = AddonContributionValidator.ReadSettings(builder.Contributions.Settings, resolved.GetSection("Addons:" + manifest.Id));
            var store = providers.CreateStore(manifest.Id);
            builder.Services.AddSingleton<IAddonTexts>(texts);
            services = providers.Build(builder, store, values);
            var named = AddonContributionValidator.Validate(manifest, builder.Contributions, services, texts, taken);
            var loaded = new LoadedAddon(manifest, folder, loadContext, services, builder.Contributions, named, values, store, texts);
            await UpgradeStoreAsync(loaded, row.StoreSchemaVersion, cancellationToken).ConfigureAwait(false);
            if (row.RestorePending)
                await RunPendingRestoreAsync(loaded, cancellationToken).ConfigureAwait(false);
            return loaded;
        }
        catch (AddonContributionException e)
        {
            await DiscardAsync(services, loadContext).ConfigureAwait(false);
            throw new AddonLoadException(e.Message, e);
        }
        catch (AddonLoadException)
        {
            await DiscardAsync(services, loadContext).ConfigureAwait(false);
            throw;
        }
#pragma warning disable CA1031 // Whatever else the addon's code throws while loading refuses only this addon.
        catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
        {
            await DiscardAsync(services, loadContext).ConfigureAwait(false);
            throw new AddonLoadException($"Loading failed with {e.GetType().Name}: {e.Message}", e);
        }
    }

    /// <summary>Contract range, <c>minServerVersion</c> and license (ADDONS.md 4.2); throws <see cref="AddonLoadException"/>.</summary>
    public static void CheckCompatibility(AddonManifest manifest, string serverVersion)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (!ContractRange.TryParse(manifest.Contract, out var range))
            throw new AddonLoadException($"The contract range '{manifest.Contract}' is invalid.");
        var contract = SemanticVersion.TryParse(ContractInfo.Version, out var version)
            ? version
            : throw new InvalidOperationException($"The contract version {ContractInfo.Version} does not parse.");
        if (!range.Contains(contract))
            throw new AddonLoadException($"The addon needs contract {manifest.Contract}, the server offers {ContractInfo.Version}.");
        if (manifest.MinServerVersion is { } minimum)
        {
            if (!SemanticVersion.TryParse(minimum, out var needed))
                throw new AddonLoadException($"minServerVersion '{minimum}' is no version.");
            if (!SemanticVersion.TryParse(serverVersion, out var server) || server < needed)
                throw new AddonLoadException($"The addon needs server version {minimum} or later, this server is {serverVersion}.");
        }
        if (!AddonLicenses.IsAllowed(manifest.License))
            throw new AddonLoadException($"The license '{manifest.License}' is not on the allowlist.");
    }

    private static IAddon CreateEntry(AddonLoadContext loadContext, AddonManifest manifest)
    {
        Assembly assembly;
        try
        {
            assembly = loadContext.LoadFromAssemblyPath(loadContext.EntryAssemblyPath);
        }
        catch (Exception e) when (e is BadImageFormatException or FileLoadException or FileNotFoundException)
        {
            throw new AddonLoadException($"The entry assembly {manifest.EntryAssembly} cannot be loaded: {e.Message}", e);
        }
        var type = assembly.GetType(manifest.EntryType, throwOnError: false)
            ?? throw new AddonLoadException($"The entry type {manifest.EntryType} is not in {manifest.EntryAssembly}.");
        if (!typeof(IAddon).IsAssignableFrom(type) || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null)
            throw new AddonLoadException($"The entry type {manifest.EntryType} is no IAddon with a public parameterless constructor.");
        try
        {
            return (IAddon)Activator.CreateInstance(type)!;
        }
        catch (TargetInvocationException e)
        {
            throw new AddonLoadException($"The constructor of {manifest.EntryType} threw: {e.InnerException?.Message}", e);
        }
    }

    private async Task UpgradeStoreAsync(LoadedAddon addon, int stored, CancellationToken cancellationToken)
    {
        var target = addon.Manifest.StoreSchemaVersion;
        AddonStoreUpgrade? upgrade = addon.Contributions.StoreUpgrades.SingleOrDefault() is { } type
            ? async (db, from, to, ct) =>
            {
                await using var scope = addon.Services.CreateAsyncScope();
                var instance = (IAddonStoreUpgrade)scope.ServiceProvider.GetRequiredService(type);
                await instance.UpgradeAsync(from, to, addon.Store.Bind(db), ct).ConfigureAwait(false);
            }
            : null;
        AddonStoreUpgradeOutcome outcome;
        try
        {
            outcome = await upgrades.RunAsync(addon.Id, stored, target, upgrade, cancellationToken).ConfigureAwait(false);
        }
        catch (AddonFailureException e)
        {
            throw new AddonLoadException($"The store upgrade from version {stored} to {target} failed: {e.InnerException?.Message}", e);
        }
        switch (outcome)
        {
            case AddonStoreUpgradeOutcome.StoredNewer:
                throw new AddonLoadException($"The stored data has store schema version {stored}, this version of the addon supports up to {target}.");
            case AddonStoreUpgradeOutcome.UpgradeMissing:
                throw new AddonLoadException($"The stored data has store schema version {stored}, the addon needs {target} and has no store upgrade.");
            case AddonStoreUpgradeOutcome.Upgraded:
                LogUpgraded(logger, addon.Id, stored, target);
                break;
        }
    }

    /// <summary>The restore follow-up steps a restore left pending for this addon (ADDONS.md 6.2), in one transaction with clearing the flag.</summary>
    private async Task RunPendingRestoreAsync(LoadedAddon addon, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var context = await RestoreContextAsync(db, cancellationToken).ConfigureAwait(false);
        var afterCommit = new List<IAfterCommit>();
        try
        {
            foreach (var step in AddonRestoreSteps.For(addon))
            {
                var result = await step.RunAsync(db, context, cancellationToken).ConfigureAwait(false);
                if (result.AfterCommit is { } effect)
                    afterCommit.Add(effect);
            }
        }
        catch (AddonFailureException e)
        {
            throw new AddonLoadException($"A pending restore follow-up step failed: {e.InnerException?.Message}", e);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await db.AddonStates.Where(a => a.AddonId == addon.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.RestorePending, false).SetProperty(a => a.Version, a => a.Version + 1), cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        foreach (var effect in afterCommit)
            effect.Committed();
    }

    /// <summary>Archive time and <c>--keep-logins</c> of the last restore (its audit entry); the time of the run when none is left.</summary>
    private async Task<RestoreFollowUpContext> RestoreContextAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        var kind = SecurityAuditKind.DatabaseRestored;
        var detail = await db.SecurityAudits.AsNoTracking().Where(a => a.Kind == kind).OrderByDescending(a => a.At).ThenByDescending(a => a.Id)
            .Select(a => a.Detail).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var archivedAt = now;
        var keepLogins = false;
        if (detail is not null && JsonNode.Parse(detail) is JsonObject audit)
        {
            if (audit["archivedAt"]?.GetValue<string>() is { } text
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                archivedAt = parsed;
            if (audit["keepLogins"] is JsonValue keep && keep.TryGetValue<bool>(out var flag))
                keepLogins = flag;
        }
        return new RestoreFollowUpContext(archivedAt, keepLogins, now);
    }

    private static async Task DiscardAsync(ServiceProvider? services, AddonLoadContext loadContext)
    {
        if (services is not null)
            await services.DisposeAsync().ConfigureAwait(false);
        loadContext.Unload();
    }

    /// <summary>
    /// A key owner may name a provider of a later addon, so it is checked once every addon is committed: the refused
    /// providers stay out of the registry at the freeze, the rest of the addon stays loaded.
    /// </summary>
    private async Task RefuseUnknownKeyOwnersAsync(BuiltInContributionNames builtIns, CancellationToken cancellationToken)
    {
        var builtInIds = builtIns.MetadataProviderIds.Concat(builtIns.CatalogueProviderIds).ToHashSet(StringComparer.Ordinal);
        var refusals = AddonContributionValidator.KeyOwnerRefusals(builtInIds, registry.Addons);
        if (refusals.Count == 0)
            return;
        registry.RefuseMetadataProviders(refusals);
        foreach (var refusal in refusals)
            LogProviderRefused(logger, refusal.AddonId, refusal.Reason);
        // One notice per addon: a notice is keyed by code and scope, a second one would replace the first message.
        foreach (var addon in refusals.GroupBy(r => r.AddonId, StringComparer.Ordinal))
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Error, AddonErrors.LoadFailed, addon.Key,
                AddonNoticeText.Truncate($"Addon {addon.Key}: {string.Join(" ", addon.Select(r => r.Reason))}"), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task FailAsync(string addonId, AddonLoadException failure, CancellationToken cancellationToken)
    {
        var reason = failure.Message.Length <= AddonState.MaxReasonLength ? failure.Message : failure.Message[..AddonState.MaxReasonLength];
        LogFailed(logger, failure.InnerException, addonId, reason);
        await StoreAsync(addonId, AddonStatus.Failed, reason, null, cancellationToken).ConfigureAwait(false);
        await notices.RaiseAsync(AdminNoticeSeverity.Error, AddonErrors.LoadFailed, addonId, AddonNoticeText.Truncate($"Addon {addonId} was not loaded: {reason}"),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stores the outcome; a loaded addon also refreshes the display data from its manifest.</summary>
    private async Task StoreAsync(string addonId, AddonStatus status, string? reason, AddonManifest? manifest, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.AddonStates.SingleAsync(a => a.AddonId == addonId, cancellationToken).ConfigureAwait(false);
        row.Status = status;
        row.Reason = reason;
        if (manifest is not null)
        {
            row.Names = JsonSerializer.Serialize(manifest.Names);
            row.Publisher = manifest.Publisher;
            row.License = manifest.License;
        }
        if (db.Entry(row).State == EntityState.Modified)
            row.UpdatedAt = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon {AddonId} {Version} loaded")]
    private static partial void LogLoaded(ILogger logger, string addonId, string version);

    [LoggerMessage(Level = LogLevel.Error, Message = "Addon {AddonId} was not loaded: {Reason}")]
    private static partial void LogFailed(ILogger logger, Exception? exception, string addonId, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Addon {AddonId}: {Reason}")]
    private static partial void LogProviderRefused(ILogger logger, string addonId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Addons folder {Name} has no state row and is ignored")]
    private static partial void LogFolderWithoutState(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Addon {AddonId}: store upgraded from schema version {From} to {To}")]
    private static partial void LogUpgraded(ILogger logger, string addonId, int from, int to);
}
