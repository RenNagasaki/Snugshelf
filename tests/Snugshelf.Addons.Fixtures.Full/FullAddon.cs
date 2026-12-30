using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// One contribution of every registry (ADDONS.md 3), with the metadata providers <c>fullmeta</c> and <c>fullfiles</c> of contract 1.4.0 and the request backend <c>bookshop</c> and media manager <c>vault</c> of contract 1.5.0, and the library type <c>casts</c>, import source <c>fullimport</c> and feed source <c>fullfeed</c> of contract 1.6.0. Handlers count their runs in the global store under
/// <see cref="FixtureState.CounterPrefix"/> and change behaviour on switches under <see cref="FixtureState.SwitchPrefix"/>;
/// both are read and written through the endpoints of <see cref="FullEndpoints"/>.
/// </summary>
public sealed class FullAddon : IAddon
{
    public const string Job = "work";
    public const string Timer = "tick";
    public const string Lock = "work-lock";
    public const int LockRank = 150;
    public const string ClientEvent = "ping";
    public const string AuditKind = "checked";
    public const string ServiceSecretAuditKind = "service-secret";
    public const string Notice = "attention";
    public const string Hub = "newest";
    public const int HubOrder = 150;
    public const string HealthCheck = "status";
    public const string Meter = "requests";
    public const string GreetingSetting = "greeting";
    public const string LimitSetting = "limit";
    public const string NewerPrefix = "newer:";
    public const string CustomPrefix = "custom:";
    public const string CspHost = "images.example.org";
    public const string ThemeSource = "themes";

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddJob<WorkJob>(Job);
        builder.AddTimer<TickTimer>(Timer, TimeSpan.FromMinutes(1));
        builder.Services.AddSingleton(new FullLock(builder.AddLock(Lock, LockRank)));
        builder.AddClientEvent(ClientEvent, PingRule.IsVisible);

        builder.OnItemPurged<ItemPurgedHandler>();
        builder.OnLibraryDeleted<LibraryDeletedHandler>();
        builder.OnUserDeleted<UserDeletedHandler>();
        builder.OnItemIdentityChanged<ItemIdentityChangedHandler>();

        builder.AddAuditKind(AuditKind);
        builder.AddAuditKind(ServiceSecretAuditKind);
        builder.AddCspSource(AddonCspDirective.ImgSrc, CspHost);
        builder.AddSetting(GreetingSetting, "hello");
        builder.AddSetting(LimitSetting, 10, v => v is >= 1 and <= 100 ? null : "limit must be between 1 and 100");

        builder.SetStoreUpgrade<FullStoreUpgrade>();
        builder.AddExportPart<ExtraExportPart>();
        builder.OnStoreUserDeleted(StoreCallbacks.UserDeletedAsync);
        builder.OnStoreItemPurge(StoreCallbacks.ItemPurgeAsync);
        builder.OnStoreItemMerge(StoreCallbacks.ItemMergeAsync);
        builder.SetMergePolicy(NewerPrefix, AddonMergePolicy.KeepNewer);
        builder.SetMergePolicy(CustomPrefix, AddonMergePolicy.Custom, StoreCallbacks.MergeCustomAsync);

        builder.AddHousekeepingStep<TrimStep>();
        builder.AddRestoreFollowUpStep<AfterRestoreStep>();
        builder.AddStartupStep<WarmUpStep>();

        builder.AddHomeHub<NewestHub>(Hub, HubOrder, new Dictionary<string, string>
        {
            ["en"] = "Newest from Full",
            ["de"] = "Neu aus Full",
        });
        builder.AddHealthCheck<StatusHealthCheck>(HealthCheck);
        builder.Services.AddSingleton(new FullMetrics(builder.AddMeter(Meter)));
        builder.AddThemeSource<FullThemeSource>(ThemeSource);
        FullMetadataProvider.Register(builder);
        FullFilesProvider.Register(builder);
        ServiceEndpoints.Register(builder);
        ImportFeedEndpoints.Register(builder);

        FullEndpoints.Map(builder);
    }

    // Own options: JsonSerializerOptions.Default caches addon types process-wide and keeps the load context alive.
    private static readonly JsonSerializerOptions JsonOptions = new();

    internal static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, JsonOptions);
}
