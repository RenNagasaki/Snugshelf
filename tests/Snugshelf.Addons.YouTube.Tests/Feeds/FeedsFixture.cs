using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Notifications;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>Jobs, timers, details and retention over the link, store and clock of an <see cref="AccountFixture"/> and a <see cref="FakeYouTube"/>.</summary>
internal sealed class FeedsFixture
{
    public const string ChannelA = AccountFixture.Channel;
    public const string ChannelB = "UCbbbbbbbbbbbbbbbbbbbbbb";

    public static readonly DateTimeOffset Noon = AccountFixture.Noon;

    public static readonly LibrarySummary First = new(new Guid("0193d0a0-0000-7000-8000-0000000000f1"), "A videos", "youtube");
    public static readonly LibrarySummary Second = new(new Guid("0193d0a0-0000-7000-8000-0000000000f2"), "B videos", "youtube");
    public static readonly LibrarySummary Movies = new(new Guid("0193d0a0-0000-7000-8000-0000000000f3"), "A movies", "movies");

    private readonly YouTubeApi _api;
    private readonly YouTubeRetentionProgress _progress = new();

    public FeedsFixture()
    {
        YouTube = new FakeYouTube(Db);
        Notifications = new FakeNotifications(Db);
        States = new OldStates();
        Libraries.Of[User] = [First];
        _api = new YouTubeApi(new Clients(new Router(YouTube, Account.Google, SubscribedAt)), Account.GetRequiredService<YouTubeQuota>());
        Live = new YouTubeLiveData(_api, Account.Account, Time);
    }

    public AccountFixture Account { get; } = new();

    public FakeDatabase Db => Account.Db;

    public FakeTimeProvider Time => Account.Time;

    public Guid User => Account.User;

    /// <summary>Comes after <see cref="User"/> in the order of the job.</summary>
    public Guid OtherUser { get; } = new("0193d0a0-0000-7000-8000-00000000000b");

    public FakeYouTube YouTube { get; }

    /// <summary>When a channel was subscribed; 2020 without an entry.</summary>
    public Dictionary<string, DateTimeOffset> SubscribedAt { get; } = [];

    public FakeNotifications Notifications { get; }

    public FakeClientEvents Events { get; } = new();

    public UserLibraries Libraries { get; } = new();

    public OldStates States { get; }

    public YouTubeLiveData Live { get; }

    public YouTubeVideoDetails Details => new(Live, new ShippedTexts(), Time, Log<YouTubeVideoDetails>());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Links the user and subscribes the channels as <c>Channel 0</c>, <c>Channel 1</c> and so on.</summary>
    public async Task<YouTubeLink> LinkAsync(params string[] channels)
    {
        YouTube.Subscriptions = [.. channels.Select((id, i) => (id, $"Channel {i}"))];
        return await Account.LinkAsync();
    }

    /// <summary>Links the second user, who sees the same library.</summary>
    public async Task<YouTubeLink> LinkOtherAsync()
    {
        Db.Users.Add(OtherUser);
        Libraries.Of[OtherUser] = [First];
        return await Account.LinkAsync(OtherUser);
    }

    public void Feed(string channelId, params (string VideoId, DateTimeOffset PublishedAt)[] videos) =>
        YouTube.Feeds[channelId] = [.. videos.Select(v => (v.VideoId, "Video", v.PublishedAt))];

    /// <summary>One run of the feed job; returns its result as JSON.</summary>
    public async Task<string> RunAsync(CancellationToken? cancellationToken = null)
    {
        var context = new JobContext();
        await new YouTubeFeedsJob(Account.Links, Account.Account, Live, _api, Account.Mutes, Account.Seen, new FakeUsers(Db), Libraries, Notifications, Events, Time,
            Log<YouTubeFeedsJob>()).RunAsync(context, cancellationToken ?? Ct);
        return context.Result!.ToJsonString();
    }

    public async Task<string> CheckAsync()
    {
        var context = new JobContext();
        await new YouTubeNotificationCheckJob(Notifications, Account.Links, Live, Log<YouTubeNotificationCheckJob>()).RunAsync(context, Ct);
        return context.Result!.ToJsonString();
    }

    public Task RunFeedsTimerAsync() =>
        new YouTubeFeedsTimer(Account.Links, new YouTubeFeedStart(new FakeUsers(Db), Libraries, Account.Jobs, Log<YouTubeFeedStart>())).RunAsync(Ct);

    /// <summary>One housekeeping run as the host does it: a new step and a new transaction per call; returns the calls and what they deleted.</summary>
    public async Task<(int Calls, int Deleted)> RunRetentionAsync(YouTubeSeenStore? seen = null)
    {
        var (now, calls, deleted, more) = (Time.GetUtcNow(), 0, 0, true);
        while (more)
        {
            await Db.RunAsync(async (transaction, stop) =>
            {
                var step = new YouTubeRetentionStep(Account.Links, seen ?? Account.Seen, Account.Mutes, _progress);
                var result = await step.RunAsync(new AddonHousekeepingContext(now, transaction.Store) { FeedStates = States }, stop);
                more = result.More;
                deleted += result.Deleted;
                return true;
            }, Ct);
            calls++;
        }
        return (calls, deleted);
    }

    public async Task<IReadOnlyList<string>> SeenAsync(Guid? userId = null) =>
        [.. (await Account.Seen.GetAsync(userId ?? User, Ct)).SelectMany(c => c.Value.Keys).Order(StringComparer.Ordinal)];

    /// <summary>The seen rows of the first user with their versions.</summary>
    public IReadOnlyList<(string Name, long Version)> SeenRows() =>
        [.. Db.Names(User, FakeDatabase.StoreArea).Where(n => n.StartsWith("seen/", StringComparison.Ordinal))
            .Select(n => (n, Db.Committed(User, FakeDatabase.StoreArea, n)!.Version))];

    private ILogger<T> Log<T>() => new Logger<T>(Account.Logs);

    private sealed class Clients(HttpMessageHandler handler) : IAddonHttpClients
    {
        public HttpClient Create(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>The own channel comes from the fake Google, everything else from YouTube.</summary>
    private sealed class Router(FakeYouTube youTube, FakeGoogle google, Dictionary<string, DateTimeOffset> subscribedAt) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _youTube = new(youTube);
        private readonly HttpMessageInvoker _google = new(google);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("/channels?", StringComparison.Ordinal) && url.Contains("mine=true", StringComparison.Ordinal))
                return await _google.SendAsync(request, cancellationToken);
            var response = await _youTube.SendAsync(request, cancellationToken);
            if (subscribedAt.Count == 0 || response.StatusCode != HttpStatusCode.OK || !url.Contains("/subscriptions?", StringComparison.Ordinal))
                return response;
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!;
            foreach (var snippet in answer["items"]!.AsArray().Select(i => i!["snippet"]!))
            {
                if (subscribedAt.TryGetValue((string)snippet["resourceId"]!["channelId"]!, out var at))
                    snippet["publishedAt"] = at.ToString("O", CultureInfo.InvariantCulture);
            }
            response.Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json");
            return response;
        }
    }

    private sealed class JobContext : IAddonJobContext
    {
        public Guid JobId => Guid.Empty;

        public JsonElement Parameters => default;

        public JsonObject? Result { get; private set; }

        public void ReportProgress(int done, int total) => Assert.InRange(done, 1, total);

        public void SetResult(JsonObject result) => Result = result;
    }
}

/// <summary>What each user sees, in name order like the host.</summary>
internal sealed class UserLibraries : ILibraryQuery
{
    public Dictionary<Guid, IReadOnlyList<LibrarySummary>> Of { get; } = [];

    public Task<IReadOnlyList<LibrarySummary>> ListAsync(AddonViewer viewer, CancellationToken cancellationToken = default) =>
        Task.FromResult(Of.GetValueOrDefault(viewer.UserId) ?? []);

    public Task<LibrarySummary?> GetAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

internal sealed class FakeClientEvents : IAddonClientEvents
{
    public List<(Guid Library, Guid User)> LibraryChanges { get; } = [];

    public void Publish(string name, object payload) => throw new NotSupportedException();

    public Task PublishLibraryChangedAsync(Guid libraryId, Guid userId, CancellationToken cancellationToken = default)
    {
        LibraryChanges.Add((libraryId, userId));
        return Task.CompletedTask;
    }
}

/// <summary>The host's notifications: one row per user, kind and dedupe key, kept in the <see cref="FakeDatabase"/> so that an unlink deletes them.</summary>
internal sealed class FakeNotifications(FakeDatabase db) : IAddonNotifications
{
    private readonly List<(Guid Id, AddonNotificationDraft Draft)> _published = [];

    /// <summary>Runs before a draft is looked at.</summary>
    public Action<AddonNotificationDraft>? Before { get; set; }

    public int Deletes { get; private set; }

    /// <summary>The stored drafts in the order they were published.</summary>
    public IReadOnlyList<AddonNotificationDraft> Stored => [.. Rows().Select(r => r.Draft)];

    public IEnumerable<string> KeysOf(Guid userId) => Stored.Where(d => d.UserId == userId).Select(d => d.DedupeKey);

    public Task<bool> PublishAsync(AddonNotificationDraft draft, CancellationToken cancellationToken)
    {
        if (db.InTransaction)
            throw new InvalidOperationException("Publish after the commit.");
        Before?.Invoke(draft);
        cancellationToken.ThrowIfCancellationRequested();
        if (db.Committed(draft.UserId, FakeDatabase.NotificationArea, Name(draft)) is not null)
            return Task.FromResult(false);
        db.Put(draft.UserId, FakeDatabase.NotificationArea, Name(draft), "row");
        _published.Add((new Guid(_published.Count + 1, 0, 0, new byte[8]), draft));
        return Task.FromResult(true);
    }

    public Task<AddonNotificationPage> ListAsync(string kind, Guid? afterId = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IAddonNotifications.MaxPageSize);
        var rows = Rows().Where(r => r.Draft.Kind == kind && (afterId is not { } after || r.Id.CompareTo(after) > 0)).ToList();
        return Task.FromResult(new AddonNotificationPage([.. rows.Take(limit).Select(r => new AddonNotificationEntry(r.Id, r.Draft.UserId, r.Draft.DedupeKey, default))],
            rows.Count > limit ? rows[limit - 1].Id : null));
    }

    public Task<int> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, IAddonNotifications.MaxPageSize);
        Deletes++;
        return Task.FromResult(_published.RemoveAll(r => ids.Contains(r.Id)));
    }

    public Task<int> DeleteForUserAsync(Guid userId, string kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    private IEnumerable<(Guid Id, AddonNotificationDraft Draft)> Rows() =>
        _published.Where(r => db.Committed(r.Draft.UserId, FakeDatabase.NotificationArea, Name(r.Draft)) is not null);

    private static string Name(AddonNotificationDraft draft) => $"{draft.Kind}:{draft.DedupeKey}";
}

/// <summary>The watched states of all users as the retention sees them.</summary>
internal sealed class OldStates : IAddonFeedStates
{
    public List<(string ExternalId, DateTimeOffset UpdatedAt)> Rows { get; } = [];

    public Task<int> DeleteOlderThanAsync(DateTimeOffset before, int limit = IAddonFeedStates.MaxPageSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IAddonFeedStates.MaxPageSize);
        var old = Rows.Where(r => r.UpdatedAt < before).Take(limit).ToHashSet();
        return Task.FromResult(Rows.RemoveAll(old.Contains));
    }

    public Task<IReadOnlyList<AddonFeedState>> GetAsync(Guid userId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<AddonFeedStatePage> ListAsync(Guid userId, string? afterExternalId = null, int limit = 100, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<AddonFeedState?> SetAsync(Guid userId, string externalId, bool? watched, int? positionSeconds, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
