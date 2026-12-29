using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>
/// The library services over the link, store and clock of an <see cref="AccountFixture"/>, whose fake Google gives the access
/// tokens; YouTube's Data API and feeds come from <see cref="FakeYouTube"/>.
/// </summary>
internal sealed class LibraryFixture : IServiceProvider
{
    public const string ChannelA = AccountFixture.Channel;
    public const string ChannelB = "UCbbbbbbbbbbbbbbbbbbbbbb";

    public static readonly DateTimeOffset Noon = AccountFixture.Noon;

    private static readonly IReadOnlyList<Registration> Registrations = RecordingBuilder.Configure(new YouTubeAddon()).Registrations;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public LibraryFixture()
    {
        YouTube = new FakeYouTube(Account.Db);
        States = new FakeStates(Account.Db, Account.Time);
        Libraries.Visible.Add(User);
        var links = Account.Links;
        Live = new YouTubeLiveData(new YouTubeApi(new Clients(YouTube), Account.GetRequiredService<YouTubeQuota>()), Account.Account, Account.Time);
        Service = new YouTubeLibraryService(Libraries, Live, Account.Account, links, Account.Mutes, new YouTubeLinkedWrites(links, States), States);
    }

    public AccountFixture Account { get; } = new();

    public FakeYouTube YouTube { get; }

    public FakeStates States { get; }

    public VisibleLibraries Libraries { get; } = new();

    public YouTubeLiveData Live { get; }

    public YouTubeLibraryService Service { get; }

    public Guid User => Account.User;

    public Guid Library => Libraries.YouTube.Id;

    public AddonViewer Viewer => new(User, false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public object? GetService(Type serviceType) => serviceType == typeof(YouTubeLibraryService) ? Service : Account.GetService(serviceType);

    /// <summary>Links the user and subscribes the channels as <c>Channel 0</c>, <c>Channel 1</c> and so on.</summary>
    public async Task<YouTubeLink> LinkAsync(params string[] channels)
    {
        YouTube.Subscriptions = [.. channels.Select((id, i) => (id, $"Channel {i}"))];
        return await Account.LinkAsync();
    }

    public async Task UnlinkAsync() => Assert.True((await Account.Account.UnlinkAsync(User, Ct)).IsOk);

    /// <summary>Calls the registered handler as the host does; <paramref name="route"/> is <c>name=value&amp;name=value?query</c>.</summary>
    public Task<AddonResult> CallAsync(string operation, string route = "", string? body = null, Guid? library = null, bool isAdmin = false, Guid? caller = null)
    {
        var parts = route.Split('?', 2);
        var values = Pairs(parts[0]).ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);
        values["libraryId"] = (library ?? Library).ToString();
        var handler = (Func<AddonLegacyRequest, Task<AddonResult>>)Assert.Single(Registrations,
            r => r.Method == nameof(IFirstPartyBuilder.HandleLegacy) && (string)r.Arguments[0]! == operation).Arguments[1]!;
        return handler(new Request(this, caller ?? User, isAdmin, values, parts.Length > 1 ? Pairs(parts[1]) : [], body));
    }

    public async Task<string> JsonAsync(string operation, string route = "", string? body = null)
    {
        var json = Assert.IsType<AddonJsonResult>(await CallAsync(operation, route, body));
        Assert.Equal(200, json.StatusCode);
        return JsonSerializer.Serialize(json.Value, json.Value.GetType(), Web);
    }

    public async Task<(int Status, string Code, string? Variant)> ProblemAsync(string operation, string route = "", string? body = null, Guid? library = null,
        Guid? caller = null)
    {
        var problem = Assert.IsType<AddonProblemResult>(await CallAsync(operation, route, body, library, caller: caller));
        return (problem.StatusCode, problem.Code, problem.Variant);
    }

    private static List<(string Name, string Value)> Pairs(string text) =>
        [.. text.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(v => v.Split('=', 2)).Select(v => (v[0], Uri.UnescapeDataString(v[1])))];

    private sealed class Clients(HttpMessageHandler handler) : IAddonHttpClients
    {
        public HttpClient Create(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Request(LibraryFixture fixture, Guid caller, bool isAdmin, Dictionary<string, string> route, List<(string Name, string Value)> query, string? body)
        : AddonLegacyRequest
    {
        public override Guid? CallerId => caller;

        public override string BasePath => "";

        public override bool IsAdmin => isAdmin;

        public override string Language => "en";

        public override IServiceProvider Services => fixture;

        public override IReadOnlyDictionary<string, string> RouteValues => route;

        public override CancellationToken RequestAborted => Ct;

        public override IReadOnlyList<string> GetQueryValues(string name) => [.. query.Where(q => q.Name == name).Select(q => q.Value)];

        public override ValueTask<T?> ReadJsonAsync<T>()
            where T : default => ValueTask.FromResult(body is null ? default : JsonSerializer.Deserialize<T>(body, Web));

        protected override string BuildAbsoluteUrl(string path) => throw new NotSupportedException();
    }
}

/// <summary>A YouTube library and one of another type, both seen by the users in <see cref="Visible"/> and by admins.</summary>
internal sealed class VisibleLibraries : ILibraryQuery
{
    public LibrarySummary YouTube { get; } = new(new Guid("0193d0a0-0000-7000-8000-0000000000f1"), "My videos", "youtube");

    public LibrarySummary Movies { get; } = new(new Guid("0193d0a0-0000-7000-8000-0000000000f2"), "Movies", "movies");

    public HashSet<Guid> Visible { get; } = [];

    public Task<IReadOnlyList<LibrarySummary>> ListAsync(AddonViewer viewer, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<LibrarySummary?> GetAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(viewer.IsAdmin || Visible.Contains(viewer.UserId) ? new[] { YouTube, Movies }.FirstOrDefault(l => l.Id == libraryId) : null);
}

/// <summary>
/// Watched states with the host's rules. Which rows exist, who holds them and what an unlink deletes is up to the
/// <see cref="FakeDatabase"/>, whose own states have no values; its transactions run through this class to get them.
/// </summary>
internal sealed class FakeStates(FakeDatabase db, TimeProvider time) : IAddonFeedStates, IAddonTransactions
{
    private readonly Dictionary<(Guid, string), AddonFeedState> _values = [];

    /// <summary>The number of ids of every read.</summary>
    public List<int> Reads { get; } = [];

    /// <summary>What the user has stored.</summary>
    public IEnumerable<AddonFeedState> Of(Guid userId) => db.Names(userId, FakeDatabase.StateArea).Select(id => _values[(userId, id)]);

    public void Put(Guid userId, string externalId, DateTimeOffset? watchedAt, int? position = null)
    {
        db.Put(userId, FakeDatabase.StateArea, externalId, "state");
        _values[(userId, externalId)] = new AddonFeedState(externalId, watchedAt, position, time.GetUtcNow());
    }

    public Task<IReadOnlyList<AddonFeedState>> GetAsync(Guid userId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(externalIds.Count, IAddonFeedStates.MaxPageSize);
        Reads.Add(externalIds.Count);
        return Task.FromResult<IReadOnlyList<AddonFeedState>>([.. Of(userId).Where(s => externalIds.Contains(s.ExternalId))]);
    }

    public Task<bool> RunAsync(Func<AddonTransaction, CancellationToken, Task<bool>> callback, CancellationToken cancellationToken = default) =>
        db.RunAsync((transaction, stop) => callback(transaction with { FeedStates = new Bound(this, transaction.FeedStates) }, stop), cancellationToken);

    public Task<AddonFeedStatePage> ListAsync(Guid userId, string? afterExternalId = null, int limit = 100, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<AddonFeedState?> SetAsync(Guid userId, string externalId, bool? watched, int? positionSeconds, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("A state is written together with the check of the link.");

    public Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<int> DeleteOlderThanAsync(DateTimeOffset before, int limit = IAddonFeedStates.MaxPageSize, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    private sealed class Bound(FakeStates owner, IAddonFeedStates rows) : IAddonFeedStates
    {
        public async Task<AddonFeedState?> SetAsync(Guid userId, string externalId, bool? watched, int? positionSeconds, CancellationToken cancellationToken = default)
        {
            var before = owner.Of(userId).FirstOrDefault(s => s.ExternalId == externalId);
            var now = (await rows.SetAsync(userId, externalId, watched, positionSeconds, cancellationToken))!.UpdatedAt;
            return owner._values[(userId, externalId)] = new AddonFeedState(externalId,
                watched switch { true => before?.WatchedAt ?? now, false => null, null => before?.WatchedAt }, positionSeconds ?? before?.PositionSeconds, now);
        }

        public Task<IReadOnlyList<AddonFeedState>> GetAsync(Guid userId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AddonFeedStatePage> ListAsync(Guid userId, string? afterExternalId = null, int limit = 100, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<int> DeleteOlderThanAsync(DateTimeOffset before, int limit = IAddonFeedStates.MaxPageSize, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
