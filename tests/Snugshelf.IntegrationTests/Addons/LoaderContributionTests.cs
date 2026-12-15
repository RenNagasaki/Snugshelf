using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Themes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The contribution checks of start step 8a that no fixture addon trips (criterion "Load checks"): each case is an
/// <see cref="IAddon"/> of this assembly, loaded from a copy of it in its own addon folder next to the Full fixture.
/// Names are namespaced by the addon id, so a collision is a second registration of the same name in one addon.
/// </summary>
public sealed class LoaderContributionTests(PostgresFixture postgres)
{
    private const string AddonId = "org.example.contrib";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<DatabaseKind, string, string> Cases()
    {
        var cases = new (Type Addon, string Reason)[]
        {
            (typeof(LongNameAddon), "job '" + new string('a', 65) + "': the name does not match"),
            (typeof(OffPatternNameAddon), "timer 'Tick Tock': the name does not match"),
            (typeof(JobCollisionAddon), "job 'work' is registered twice."),
            (typeof(ClientEventCollisionAddon), "client event 'ping' is registered twice."),
            (typeof(EndpointCollisionAddon), "endpoint 'GET items/{x}' collides with 'GET items/{y}'."),
            (typeof(LockCollisionAddon), "lock 'gate' is registered twice."),
            (typeof(LockRankAddon), "lock 'gate': rank 50 is outside the addon band"),
            (typeof(ClientEventWithoutRuleAddon), "client event 'ping' has no visibility rule."),
            (typeof(ThrowingRuleAddon), "client event 'ping': the visibility rule threw in the self-check"),
            (typeof(ShortTimerAddon), "timer 'tick': interval 00:00:30 is outside 00:01:00..1.00:00:00."),
            (typeof(LongTimerAddon), "timer 'tick': interval 1.01:00:00 is outside 00:01:00..1.00:00:00."),
            (typeof(OpenApiSegmentAddon), "endpoint 'GET openapi.json': the first segment 'openapi.json' is reserved for the host."),
            (typeof(EnabledSegmentAddon), "endpoint 'PUT enabled/{value}': the first segment 'enabled' is reserved for the host."),
            (typeof(UnlistedThemeSourceAddon), "'tunes' is registered but not listed in contributes.themeSources."),
            (typeof(OffPatternThemeSourceAddon), "theme source 'Tunes': the name does not match"),
        };
        var data = new TheoryData<DatabaseKind, string, string>();
        foreach (var kind in (DatabaseKind[])[DatabaseKind.Postgres, DatabaseKind.Sqlite])
        {
            foreach (var (addon, reason) in cases)
                data.Add(kind, addon.FullName!, reason);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_refused_contribution_fails_only_that_addon(DatabaseKind kind, string entryType, string reason)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var addon = new AddonFixture(AppContext.BaseDirectory, AddonId, "1.0.0");
        var folder = AddonFixtures.Folder(db, addon);
        Directory.CreateDirectory(folder);
        File.Copy(typeof(LoaderContributionTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = AddonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.0 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = entryType },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Contribution check" },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, AddonId, "1.0.0");

        await using var host = await AddonFixtures.StartAsync(db);

        await LoaderTests.AssertFailedAsync(host, addon, reason, AddonFixture.Full);
    }
}

public sealed class LongNameAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddJob<NoJob>(new string('a', 65));
}

public sealed class OffPatternNameAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddTimer<NoTimer>("Tick Tock", TimeSpan.FromMinutes(5));
}

public sealed class JobCollisionAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddJob<NoJob>("work");
        builder.AddJob<NoJob>("work");
    }
}

public sealed class ClientEventCollisionAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddClientEvent("ping", (_, _) => true);
        builder.AddClientEvent("ping", (_, _) => false);
    }
}

public sealed class EndpointCollisionAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.MapGet("items/{x}", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle);
        builder.MapGet("items/{y}", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle);
    }
}

public sealed class LockCollisionAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        builder.AddLock("gate", 150);
        builder.AddLock("gate", 160);
    }
}

public sealed class LockRankAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddLock("gate", 50);
}

public sealed class ClientEventWithoutRuleAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddClientEvent("ping", null!);
}

public sealed class ThrowingRuleAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddClientEvent("ping", (_, _) => throw new InvalidOperationException("no rule yet"));
}

public sealed class ShortTimerAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddTimer<NoTimer>("tick", TimeSpan.FromSeconds(30));
}

public sealed class LongTimerAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddTimer<NoTimer>("tick", TimeSpan.FromHours(25));
}

public sealed class OpenApiSegmentAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.MapGet("openapi.json", AddonEndpointPolicy.Api, AddonRateLimit.Api, NoEndpoint.Handle);
}

public sealed class EnabledSegmentAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.MapPut("enabled/{value}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, NoEndpoint.Handle);
}

public sealed class UnlistedThemeSourceAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddThemeSource<NoThemeSource>("tunes");
}

public sealed class OffPatternThemeSourceAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => builder.AddThemeSource<NoThemeSource>("Tunes");
}

public sealed class NoThemeSource : IThemeSource
{
    public Task<IReadOnlyList<ThemeCandidate>> FindAsync(ThemeQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ThemeCandidate>>([]);
}

public sealed class NoJob : IAddonJobHandler
{
    public Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class NoTimer : IAddonTimer
{
    public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal static class NoEndpoint
{
    public static Task<AddonResult> Handle(AddonRequest request) => Task.FromResult(AddonResult.NoContent());
}
