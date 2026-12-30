using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>The current season over a fake web and a fake store, and the catalogue provider that serves it.</summary>
internal sealed class AnimeFixture
{
    public AnimeFixture(ILoggerFactory? logs = null)
    {
        logs ??= NullLoggerFactory.Instance;
        var context = new AddonContext("snugshelf.tmdb", "0.1.0", AppContext.BaseDirectory, logs, Clock);
        Client = new TmdbClient(Web, new FakeSettings("v3key", TimeSpan.Zero), context);
        AniList = new AniListClient(Web, context);
        Mapping = new AnimeMappingStore(Store, Store, context);
        Season = new AnimeCurrentSeason(AniList, Client, Mapping, context, new Logger<AnimeCurrentSeason>(logs));
        Provider = new TmdbCatalogueProvider(Client, new TmdbBudget(context), new TmdbAiredSeasons(Client, context), Season);
        Job = new AnimeMappingJob(Web, Mapping, context, new Logger<AnimeMappingJob>(logs));
        Context = context;
    }

    // No timer fires on its own; the only retry wait is zero.
    public TestClock Clock { get; } = new();

    public AnimeWeb Web { get; } = new();

    public FakeStore Store { get; } = new();

    public AddonContext Context { get; }

    public TmdbClient Client { get; }

    public AniListClient AniList { get; }

    public AnimeMappingStore Mapping { get; }

    public AnimeCurrentSeason Season { get; }

    public TmdbCatalogueProvider Provider { get; }

    public AnimeMappingJob Job { get; }
}

/// <summary>A request with the name of the client that sent it.</summary>
internal sealed record WebRequest(string Client, HttpMethod Method, Uri Address, string Body);

/// <summary>
/// AniList, TMDB and the mapping server for parallel requests: answers per path (without query) in the order given, the last one
/// stays; an unknown path is 404. A held path answers only after its release.
/// </summary>
internal sealed class AnimeWeb : IAddonHttpClients
{
    public const string AniListPath = "/";

    public const string MappingPath = "/Fribb/anime-lists/master/anime-list-full.json";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Queue<Func<HttpResponseMessage>>> _answers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource> _held = new(StringComparer.Ordinal);
    private readonly List<WebRequest> _requests = [];
    private readonly SemaphoreSlim _arrived = new(0);

    /// <summary>Runs when a held request is cancelled; the request ends after it.</summary>
    public Func<Task> OnCancelled { get; set; } = () => Task.CompletedTask;

    /// <summary>What an answer of the path waits for, <c>null</c> = nothing.</summary>
    public Func<string, CancellationToken, Task>? Wait { get; set; }

    public IReadOnlyList<WebRequest> Requests
    {
        get
        {
            lock (_gate)
                return [.. _requests];
        }
    }

    public int CountOf(string path) => Requests.Count(r => r.Address.AbsolutePath == path);

    public HttpClient Create(string name) => new(new Handler(this, name));

    public AnimeWeb On(string path, string body, HttpStatusCode status = HttpStatusCode.OK, params (string Name, string Value)[] headers) =>
        On(path, () =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            foreach (var (name, value) in headers)
                response.Headers.Add(name, value);
            return response;
        });

    public AnimeWeb On(string path, Func<HttpResponseMessage> answer)
    {
        lock (_gate)
        {
            if (!_answers.TryGetValue(path, out var queue))
                _answers[path] = queue = new Queue<Func<HttpResponseMessage>>();
            queue.Enqueue(answer);
        }
        return this;
    }

    /// <summary>Drops the answers of <paramref name="path"/>.</summary>
    public AnimeWeb Clear(string path)
    {
        lock (_gate)
            _answers.Remove(path);
        return this;
    }

    public AnimeWeb Hold(string path)
    {
        lock (_gate)
            _held[path] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return this;
    }

    public void Release(string path)
    {
        lock (_gate)
        {
            _held[path].SetResult();
            _held.Remove(path);
        }
    }

    /// <summary>Completes when <paramref name="count"/> more requests were held or wait on the clock.</summary>
    public async Task ArrivedAsync(CancellationToken cancellationToken, int count = 1)
    {
        for (var i = 0; i < count; i++)
            await _arrived.WaitAsync(cancellationToken);
    }

    /// <summary>One page of AniList.</summary>
    public static string Page(bool hasNext, params AniListEntry[] entries) => new JsonObject
    {
        ["data"] = new JsonObject
        {
            ["Page"] = new JsonObject
            {
                ["pageInfo"] = new JsonObject { ["hasNextPage"] = hasNext },
                ["media"] = new JsonArray([.. entries.Select(e => new JsonObject
                {
                    ["id"] = e.Id,
                    ["format"] = e.Format,
                    ["title"] = new JsonObject { ["english"] = e.English, ["romaji"] = e.Romaji },
                    ["startDate"] = new JsonObject { ["year"] = e.Year },
                })]),
            },
        },
    }.ToJsonString();

    private async Task<HttpResponseMessage> AnswerAsync(string client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Task? held;
        lock (_gate)
        {
            _requests.Add(new WebRequest(client, request.Method, request.RequestUri, body));
            held = _held.GetValueOrDefault(path)?.Task;
        }
        if (held is not null)
        {
            _arrived.Release();
            try
            {
                await held.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                await OnCancelled();
                throw;
            }
        }
        else if (Wait is { } wait)
        {
            var answer = wait(path, cancellationToken);
            if (!answer.IsCompleted)
                _arrived.Release();
            await answer;
        }
        lock (_gate)
        {
            if (!_answers.TryGetValue(path, out var queue))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return (queue.Count > 1 ? queue.Dequeue() : queue.Peek())();
        }
    }

    private sealed class Handler(AnimeWeb web, string name) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            web.AnswerAsync(name, request, cancellationToken);
    }
}

/// <summary>
/// The global rows of the addon with the rules of the host's store: versions start at 1, a write with another version is a conflict
/// and writes happen only inside a transaction, which stores everything or nothing.
/// </summary>
internal sealed class FakeStore : IAddonStore, IAddonTransactions
{
    private readonly Dictionary<string, (string Value, long Version)> _rows = new(StringComparer.Ordinal);

    /// <summary>Every row as key, value and version.</summary>
    public IReadOnlyList<(string RowKey, string Value, long Version)> Rows => [.. _rows.Select(ToRow).OrderBy(r => r.RowKey, StringComparer.Ordinal)];

    /// <summary>Runs inside a transaction before each write, as if another writer committed at that moment.</summary>
    public Action<string>? BeforeWrite { get; set; }

    /// <summary>Refuses every write of this row as over the limit.</summary>
    public string? FullAt { get; set; }

    /// <summary>Fails every read.</summary>
    public Exception? Failure { get; set; }

    public int Commits { get; private set; }

    public void Put(string rowKey, string value) => _rows[rowKey] = (value, _rows.GetValueOrDefault(rowKey).Version + 1);

    public Task<AddonStoreEntry?> GetAsync(AddonStoreTarget target, string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Read(_rows, target, key));

    public Task<AddonStorePage> ListAsync(AddonStoreTarget target, string keyPrefix, string? afterKey = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
            throw Failure;
        var found = Rows.Where(r => r.RowKey.StartsWith(keyPrefix, StringComparison.Ordinal)).Select(r => Read(_rows, target, r.RowKey)!).ToList();
        return Task.FromResult(found.Count > limit ? throw new NotSupportedException("Only one page.") : new AddonStorePage(found, null));
    }

    public Task<AddonStoreUserPage> ListUsersAsync(string key, Guid? afterUserId = null, int limit = 100, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<AddonStoreWriteResult> SetAsync(AddonStoreTarget target, string key, JsonElement value, long? expectedVersion = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Writes belong in a transaction.");

    public Task<AddonStoreStatus> DeleteAsync(AddonStoreTarget target, string key, long? expectedVersion = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Writes belong in a transaction.");

    public async Task<bool> RunAsync(Func<AddonTransaction, CancellationToken, Task<bool>> callback, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bound = new Bound(this);
        if (!await callback(new AddonTransaction(bound, null!, null!, null!, null!), cancellationToken))
            return false;
        foreach (var (rowKey, row) in bound.Changes)
            _rows[rowKey] = row;
        Commits++;
        return true;
    }

    private static (string RowKey, string Value, long Version) ToRow(KeyValuePair<string, (string Value, long Version)> row)
    {
        var (rowKey, (value, version)) = row;
        return (rowKey, value, version);
    }

    private static AddonStoreEntry? Read(Dictionary<string, (string Value, long Version)> rows, AddonStoreTarget target, string rowKey)
    {
        Assert.Equal(AddonStoreTarget.Global(), target);
        return rows.TryGetValue(rowKey, out var row)
            ? new AddonStoreEntry(target, rowKey, JsonDocument.Parse(row.Value).RootElement, row.Version, DateTimeOffset.UnixEpoch)
            : null;
    }

    private sealed class Bound(FakeStore owner) : IAddonStore
    {
        public Dictionary<string, (string Value, long Version)> Changes { get; } = new(StringComparer.Ordinal);

        public Task<AddonStoreEntry?> GetAsync(AddonStoreTarget target, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(Read(Changes, target, key) ?? Read(owner._rows, target, key));

        public Task<AddonStoreWriteResult> SetAsync(AddonStoreTarget target, string key, JsonElement value, long? expectedVersion = null,
            CancellationToken cancellationToken = default)
        {
            owner.BeforeWrite?.Invoke(key);
            var stored = Read(owner._rows, target, key)?.Version;
            if (expectedVersion is null)
                throw new NotSupportedException("The write checks no version.");
            if (expectedVersion != (stored ?? AddonStoreVersions.Absent))
                return Task.FromResult(new AddonStoreWriteResult(AddonStoreStatus.Conflict));
            if (key == owner.FullAt)
                return Task.FromResult(new AddonStoreWriteResult(AddonStoreStatus.StoreLimit));
            Changes[key] = (value.GetRawText(), (stored ?? 0) + 1);
            return Task.FromResult(new AddonStoreWriteResult(AddonStoreStatus.Ok, (stored ?? 0) + 1));
        }

        public Task<AddonStorePage> ListAsync(AddonStoreTarget target, string keyPrefix, string? afterKey = null, int limit = 100,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AddonStoreUserPage> ListUsersAsync(string key, Guid? afterUserId = null, int limit = 100, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AddonStoreStatus> DeleteAsync(AddonStoreTarget target, string key, long? expectedVersion = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
