using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Addons.VideoUpgrade;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.YouTube;
using Snugshelf.Server.Tests.Addons.Packages;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUpgrade;

/// <summary>
/// One database started by a row of images: the new one with the real package of <c>snugshelf.youtube</c> and
/// <see cref="FakeYouTube"/>, or the previous one, simulated by an empty bundle. Every start has a clock that stands still an
/// hour after the one before it, so no timer fires.
/// </summary>
internal sealed class YouTubeUpgradeHost : IDisposable
{
    /// <summary>An hour after <see cref="OldYouTubeData.SeededAt"/>; the first start is the one that seeds.</summary>
    private static readonly DateTimeOffset FirstStart = OldYouTubeData.SeededAt;

    private readonly FirstPartyHost _images;
    private string? _bundle;
    private int _starts;

    private YouTubeUpgradeHost(FirstPartyHost images) => _images = images;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db => _images.Db;

    public FakeYouTube Fake { get; } = new()
    {
        RefreshToken = OldYouTubeData.LinkedToken,
        Subscriptions =
        [
            new(YouTubeHosts.ChannelA, "Werkstatt", OldYouTubeData.SeededAt.AddYears(-1)), new(YouTubeHosts.ChannelB, "Garten", OldYouTubeData.SeededAt.AddYears(-1)),
        ],
    };

    /// <summary>The time of the last start.</summary>
    public DateTimeOffset Now { get; private set; }

    /// <summary>A database the previous image has run on, filled by it with <see cref="OldYouTubeData"/>.</summary>
    public static async Task<(YouTubeUpgradeHost Host, OldYouTubeData Old)> CreateOldAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = new YouTubeUpgradeHost(await FirstPartyHost.CreateAsync(kind, postgres));
        host.Fake.Feed(YouTubeHosts.ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Regal", OldYouTubeData.SeededAt.AddHours(-3)));
        host.Fake.Feed(YouTubeHosts.ChannelB, "Garten", null, ("BBBBBBBBBB1", "Beet", OldYouTubeData.SeededAt.AddHours(-3)));
        return (host, await host.StartPreviousAsync(OldYouTubeData.SeedAsync));
    }

    public Task<DatabaseRows> RowsAsync() => DatabaseRows.ReadAsync(Db);

    public Task<AddonState> StateAsync() => _images.StateAsync(AddonFixtures.YouTubeId);

    public Task StartNewAsync() => StartNewAsync(_ => Task.FromResult(0));

    public Task<T> StartNewAsync<T>(Func<ItemHost, Task<T>> read) => StartAsync(_bundle ??= Bundle(), read);

    public Task<T> StartPreviousAsync<T>(Func<ItemHost, Task<T>> read) => StartAsync(Path.Combine(Db.Root, "no-bundle"), read);

    /// <summary>The rows of the addon a client could list, by user (null = global) and key.</summary>
    public async Task<SortedDictionary<string, string>> StoreAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        var rows = await context.AddonData.AsNoTracking().Where(d => d.AddonId == AddonFixtures.YouTubeId && !d.Key.StartsWith("$")).ToListAsync(Ct);
        return new SortedDictionary<string, string>(rows.ToDictionary(d => $"{d.UserId} {d.Key}", d => d.Value), StringComparer.Ordinal);
    }

    /// <summary>The watched states of all users as <c>user video watchedAt position</c>.</summary>
    public async Task<IReadOnlyList<string>> StatesAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.FeedEntryStates.AsNoTracking().ToListAsync(Ct))
            .Select(s => $"{s.UserId} {s.ExternalId} {s.WatchedAt:O} {s.PositionSeconds}").Order(StringComparer.Ordinal)];
    }

    /// <summary>The bells of the subscribed channels, which asks YouTube with the user's token.</summary>
    public static async Task<IReadOnlyList<(string Channel, bool Bell)>> BellsAsync(ItemHost host, OldYouTubeData old, Guid user) =>
        [.. (await host.ReadAsync<SubscriptionPageAnswer>(await SendAsync(host, old, HttpMethod.Get, "/channels", user))).Items
            .Select(s => (s.ChannelId, s.Bell)).OrderBy(s => s.ChannelId, StringComparer.Ordinal)];

    public static Task<HttpResponseMessage> SendAsync(ItemHost host, OldYouTubeData old, HttpMethod method, string rest, Guid user, object? body = null) =>
        host.SendAsync(method, $"/youtube/libraries/{old.Library}{rest}", body, user);

    public static async Task OkAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    public static async Task<(HttpStatusCode Status, string Code)> ProblemAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    private Task<T> StartAsync<T>(string bundle, Func<ItemHost, Task<T>> read)
    {
        Now = FirstStart.AddHours(_starts++);
        return _images.StartOnceAsync(bundle, read, s => YouTubeHosts.Configure(s, Fake, new FakeTimeProvider(Now)), ("Library:FileWatcher", "false"));
    }

    private string Bundle()
    {
        var output = BundledAddonPaths.All.Single(p =>
            JsonNode.Parse(File.ReadAllText(Path.Combine(p, "addon.json")))!["id"]!.GetValue<string>() == AddonFixtures.YouTubeId);
        return _images.Bundle(TestPackages.Build(output, new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey }));
    }

    public void Dispose() => Db.Dispose();
}
