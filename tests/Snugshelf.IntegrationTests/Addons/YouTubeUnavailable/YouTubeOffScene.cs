using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.Data.YouTube;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.YouTube;
using Snugshelf.Tests.Shared.FirstParty;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;

/// <summary>Why <c>snugshelf.youtube</c> is not loaded at a start.</summary>
public enum NotLoaded
{
    Disabled,

    /// <summary>The stored data has a newer store schema than the addon, so the load refuses it.</summary>
    Failed,

    /// <summary>The image brings only the other first-party addons.</summary>
    Missing,
}

/// <summary>Status and body of an answer; <see cref="Location"/> of a redirect.</summary>
internal sealed record Answer(HttpStatusCode Status, string Body, string? Location)
{
    public JsonNode Json => JsonNode.Parse(Body)!;

    public string? Code => (string?)Json["code"];
}

/// <summary>
/// Starts on one database around the switch of the bundled <c>snugshelf.youtube</c>. The user has a linked account, a
/// muted channel, two seen videos, a watched one, a notification for <see cref="VideoA"/> and the rows of the image before
/// the addon. Every answer read through this class and every log line is searched for tokens and the client secret.
/// </summary>
internal sealed class YouTubeOffScene : IAsyncDisposable
{
    public const string VideoA = "AAAAAAAAAA1";
    public const string VideoB = "BBBBBBBBBB1";
    public const string OwnPlaylist = "PLmine";

    public static readonly string[] AllRows =
        [AddonSecretStore.KeyPrefix + YouTubeStoreLayout.RefreshTokenSecret, "link", "mutes", "seen", "state", "notification", "old link", "old mute", "old seen"];

    private static readonly TestFirstPartyBundle WithoutYouTube =
        new([.. BundledAddonPaths.All.Where(p => (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(p, "addon.json")))!["id"] != AddonFixtures.YouTubeId)]);

    private readonly HashSet<string> _secrets;

    private YouTubeOffScene(YouTubeScene scene)
    {
        (Host, Fake, Clock, Library, User) = scene;
        _secrets = [Fake.RefreshToken, Uri.EscapeDataString(Fake.RefreshToken), Fake.AccessToken, FakeYouTube.ClientSecret];
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ItemHost Host { get; private set; }

    public FakeYouTube Fake { get; }

    public FakeTimeProvider Clock { get; }

    public Guid Library { get; }

    public Guid User { get; }

    public static async Task<YouTubeOffScene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var fake = new FakeYouTube
        {
            Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1)), new(ChannelB, "Garten", Start.AddYears(-1))],
        };
        fake.Feed(ChannelA, "Werkstatt", null, (VideoA, "Regal bauen", Start.AddHours(-1)));
        fake.Feed(ChannelB, "Garten", null, (VideoB, "Beet anlegen", Start.AddHours(-1)));
        fake.Videos[VideoA] = new FakeYouTube.Video("Regal bauen", ChannelA, "Werkstatt", Start.AddHours(-1));
        fake.Videos[VideoB] = new FakeYouTube.Video("Beet anlegen", ChannelB, "Garten", Start.AddHours(-1));
        fake.Uploads[ChannelA] = [new(VideoA, "Regal bauen", Start.AddHours(-1))];
        fake.Playlists[OwnPlaylist] = new FakeYouTube.Playlist("Merkliste", [new(VideoB, "Beet anlegen", Start.AddHours(-1))]);
        var scene = new YouTubeOffScene(await LinkedSceneAsync(kind, postgres, fake));
        try
        {
            await scene.FillAsync(scene.User);
            Assert.Equal(1, (await YouTubeBackend.RunFeedsAsync(scene.Host))["notifications"]);
            await YouTubeBackend.SeedOldRowsAsync(scene.Host, scene.User);
            await scene.AddStoredSecretsAsync();
            return scene;
        }
        catch
        {
            await scene.DisposeAsync();
            throw;
        }
    }

    /// <summary>Another linked user with the same rows.</summary>
    public async Task<Guid> AddLinkedUserAsync()
    {
        var user = await UserAsync(Host, Library);
        Assert.Equal("/account/youtube", await LinkAsync(Host, user));
        await FillAsync(user);
        await YouTubeBackend.SeedOldRowsAsync(Host, user);
        await using (var db = await Host.ContextAsync())
        {
            db.UserNotifications.Add(new UserNotification
            {
                UserId = user, Kind = YouTubeBackend.NotificationKind, DedupeKey = "yt:" + VideoA, PayloadJson = $$"""{"videoId":"{{VideoA}}"}""", CreatedAt = Start,
            });
            await db.SaveChangesAsync(Ct);
        }
        await AddStoredSecretsAsync();
        return user;
    }

    private async Task FillAsync(Guid user)
    {
        await AnswerAsync(HttpMethod.Put, $"/youtube/libraries/{Library}/channels/{ChannelB}/bell", new { on = false }, user, HttpStatusCode.OK);
        await AnswerAsync(HttpMethod.Put, $"/youtube/libraries/{Library}/videos/{VideoB}/state", new { watched = true }, user, HttpStatusCode.OK);
    }

    /// <summary>The encrypted values must not reach a client or a log either.</summary>
    private async Task AddStoredSecretsAsync()
    {
        await using var db = await Host.ContextAsync();
        var stored = await db.AddonData.AsNoTracking().Where(d => d.AddonId == AddonFixtures.YouTubeId && d.Key.StartsWith(AddonSecretStore.KeyPrefix))
            .Select(d => d.Value).ToListAsync(Ct);
        Assert.NotEmpty(stored);
        _secrets.UnionWith(stored.Select(v => JsonSerializer.Deserialize<string>(v)!));
    }

    /// <summary><c>PUT /addons/snugshelf.youtube/enabled</c>; the addon goes or comes with the next start.</summary>
    public async Task SetEnabledAsync(bool enabled) =>
        await AnswerAsync(HttpMethod.Put, $"/addons/{AddonFixtures.YouTubeId}/enabled", new { enabled }, null, HttpStatusCode.OK);

    /// <summary>Stops the server and starts it with the addon not loaded for <paramref name="reason"/>.</summary>
    public async Task RestartWithoutAsync(NotLoaded reason = NotLoaded.Disabled, Action<SnugshelfDbContext>? whileStopped = null)
    {
        if (reason == NotLoaded.Disabled)
            await SetEnabledAsync(false);
        await StopAsync();
        await using (var db = Host.Db.CreateContexts().CreateDbContext())
        {
            if (reason == NotLoaded.Failed)
                (await db.AddonStates.SingleAsync(a => a.AddonId == AddonFixtures.YouTubeId, Ct)).StoreSchemaVersion = YouTubeStoreLayout.Version + 1;
            whileStopped?.Invoke(db);
            await db.SaveChangesAsync(Ct);
        }
        await StartAgainAsync(reason == NotLoaded.Missing ? WithoutYouTube : TestFirstPartyBundle.Default, reason switch
        {
            NotLoaded.Disabled => AddonStatus.Disabled,
            NotLoaded.Failed => AddonStatus.Failed,
            _ => AddonStatus.Missing,
        });
    }

    /// <summary>Enables the addon and starts the server again.</summary>
    public async Task RestartEnabledAsync()
    {
        await SetEnabledAsync(true);
        await StopAsync();
        await StartAgainAsync(TestFirstPartyBundle.Default, AddonStatus.Loaded);
    }

    private async Task StopAsync()
    {
        AssertNoSecretLogged();
        await Host.StopAsync();
        Fake.ClearCalls();
    }

    private async Task StartAgainAsync(TestFirstPartyBundle bundle, AddonStatus expected)
    {
        Host = await AddonFixtures.StartAsync(Host.Db, s =>
        {
            Configure(s, Fake, Clock);
            s.UseFirstPartyBundle(bundle);
        });
        Assert.Equal(expected, (await AddonFixtures.StateAsync(Host.Db, AddonFixtures.YouTubeId)).Status);
    }

    /// <summary>A request as <paramref name="user"/> (null: the admin).</summary>
    public async Task<Answer> AnswerAsync(HttpMethod method, string url, object? body = null, Guid? user = null, HttpStatusCode? expected = null)
    {
        using var response = await Host.SendAsync(method, url, body, user);
        var answer = await ReadAsync(response);
        Assert.True(expected is null || answer.Status == expected, $"{method} {url}: {answer.Status} {answer.Body}");
        return answer;
    }

    public async Task<JsonNode> GetAsync(string url, Guid? user = null) => (await AnswerAsync(HttpMethod.Get, url, null, user, HttpStatusCode.OK)).Json;

    /// <summary>The OAuth callback as the browser calls it, without a sign-in.</summary>
    public async Task<Answer> CallbackAsync()
    {
        using var response = await Host.Client.GetAsync("/api/v1/youtube/oauth/callback?state=some-state&code=auth-code-1", Ct);
        return await ReadAsync(response);
    }

    private async Task<Answer> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        AssertNoSecret(body + response.Headers);
        return new Answer(response.StatusCode, body, response.Headers.Location?.OriginalString);
    }

    private void AssertNoSecret(string text) => Assert.All(_secrets, secret => Assert.DoesNotContain(secret, text, StringComparison.Ordinal));

    public void AssertNoSecretLogged()
    {
        var lines = Host.Host.Logs.RenderedWithProperties().Concat(Host.Host.Logs.Events.Select(e => $"{e.Exception}")).ToList();
        Assert.NotEmpty(lines);
        AssertNoSecret(string.Join('\n', lines));
    }

    /// <summary>Every operation the server maps below <c>/youtube</c> but the callback, with the ids of this scene in the path.</summary>
    public IReadOnlyList<(string Name, HttpMethod Method, string Url)> Operations()
    {
        const string callback = "youTubeOAuthCallback";
        const string prefix = "api/v1";
        var mapped = Host.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Endpoint: e, Path: e.RoutePattern.RawText!.TrimStart('/')))
            .Where(e => e.Path.StartsWith(prefix + "/youtube/", StringComparison.Ordinal))
            .Select(e => (Name: e.Endpoint.Metadata.GetRequiredMetadata<IEndpointNameMetadata>().EndpointName,
                Method: new HttpMethod(Assert.Single(e.Endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods)),
                Url: e.Path[prefix.Length..].TrimEnd('/')
                    .Replace("{libraryId:guid}", Library.ToString(), StringComparison.Ordinal)
                    .Replace("{channelId}", ChannelA, StringComparison.Ordinal)
                    .Replace("{playlistId}", OwnPlaylist, StringComparison.Ordinal)
                    .Replace("{videoId}", VideoA, StringComparison.Ordinal)))
            .OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
        Assert.Equal(16, mapped.Count);
        Assert.DoesNotContain(mapped, e => e.Url.Contains('{', StringComparison.Ordinal));
        Assert.Single(mapped, e => e.Name == callback);
        return [.. mapped.Where(e => e.Name != callback)];
    }

    /// <summary>
    /// Every stored column of the YouTube rows, one line per row: <see cref="StoreRowsAsync"/>, notifications and the rows of
    /// the image before the addon; of one user, or of all with the global rows.
    /// </summary>
    public async Task<List<string>> StoredAsync(Guid? user = null)
    {
        var store = await StoreRowsAsync(user);
        await using var db = await Host.ContextAsync();
        return
        [
            .. store,
            .. Lines(await db.UserNotifications.AsNoTracking().Where(n => user == null || n.UserId == user).ToListAsync(Ct)),
            .. Lines(await db.YouTubeAccountLinks.AsNoTracking().Where(l => user == null || l.UserId == user).ToListAsync(Ct)),
            .. Lines(await db.YouTubeChannelMutes.AsNoTracking().Where(m => user == null || m.UserId == user).ToListAsync(Ct)),
            .. Lines(await db.YouTubeSeenVideos.AsNoTracking().Where(v => user == null || v.UserId == user).ToListAsync(Ct)),
        ];
    }

    /// <summary>The addon store with its secrets and the watched states: what only the addon's own retention may delete.</summary>
    public async Task<List<string>> StoreRowsAsync(Guid? user = null)
    {
        await using var db = await Host.ContextAsync();
        return
        [
            .. Lines(await db.AddonData.AsNoTracking().Where(d => d.AddonId == AddonFixtures.YouTubeId && (user == null || d.UserId == user)).ToListAsync(Ct)),
            .. Lines(await db.FeedEntryStates.AsNoTracking().Where(s => user == null || s.UserId == user).ToListAsync(Ct)),
        ];
    }

    private static IEnumerable<string> Lines<T>(IEnumerable<T> rows)
        where T : Entity => rows.OrderBy(r => r.Id).Select(r => $"{typeof(T).Name} {JsonSerializer.Serialize(r)}");

    /// <summary>What <paramref name="user"/> still has, by table and store row; a linked user of this scene has <see cref="AllRows"/>.</summary>
    public async Task<List<string>> TablesAsync(Guid user)
    {
        await using var db = await Host.ContextAsync();
        var names = await db.AddonData.Where(d => d.AddonId == AddonFixtures.YouTubeId && d.UserId == user).Select(d => d.Key).ToListAsync(Ct);
        return
        [
            .. names.Select(k => k.StartsWith(YouTubeStoreLayout.SeenKeyPrefix, StringComparison.Ordinal) ? "seen" : k).Distinct().Order(StringComparer.Ordinal),
            .. Enumerable.Repeat("state", await db.FeedEntryStates.CountAsync(s => s.UserId == user, Ct)),
            .. Enumerable.Repeat("notification", await db.UserNotifications.CountAsync(n => n.UserId == user, Ct)),
            .. await OldRowsAsync(user),
        ];
    }

    /// <summary>The rows of the image before the addon that <paramref name="user"/> still has.</summary>
    public async Task<List<string>> OldRowsAsync(Guid user)
    {
        await using var db = await Host.ContextAsync();
        return
        [
            .. Enumerable.Repeat("old link", await db.YouTubeAccountLinks.CountAsync(l => l.UserId == user, Ct)),
            .. Enumerable.Repeat("old mute", await db.YouTubeChannelMutes.CountAsync(m => m.UserId == user, Ct)),
            .. Enumerable.Repeat("old seen", await db.YouTubeSeenVideos.CountAsync(v => v.UserId == user, Ct)),
            .. Enumerable.Repeat("old notification", await db.UserNotifications.CountAsync(n => n.UserId == user && n.Kind == YouTubeOldRows.OldNotificationKind, Ct)),
        ];
    }

    /// <summary>The ids of every job of the addon.</summary>
    public async Task<List<Guid>> JobsAsync()
    {
        await using var db = await Host.ContextAsync();
        return await db.Jobs.Where(j => j.Kind.StartsWith(AddonFixtures.YouTubeId + ":")).Select(j => j.Id).OrderBy(id => id).ToListAsync(Ct);
    }

    /// <summary>Waits until <paramref name="count"/> feed jobs have ended; returns the newest.</summary>
    public async Task<Job> WaitForFeedJobsAsync(int count)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var db = await Host.ContextAsync();
            var ended = await db.Jobs.AsNoTracking().Where(j => j.Kind == YouTubeBackend.FeedsJobKind && j.FinishedAt != null).ToListAsync(Ct);
            if (ended.Count >= count)
                return ended.OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).Last();
            Assert.True(DateTime.UtcNow < deadline, $"{ended.Count} of {count} feed jobs ended\n{Host.Host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
