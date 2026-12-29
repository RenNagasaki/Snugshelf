using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The addon's own service registrations over a <see cref="FakeDatabase"/>, a fake Google and a stopped clock.</summary>
internal sealed class AccountFixture : IServiceProvider
{
    public const string Client = "client-1.apps.example";
    public const string ClientSecret = "secret-of-client-1";
    public const string Channel = "UCaaaaaaaaaaaaaaaaaaaaaa";
    public const string OwnChannel = "UCownownownownownownownw";
    public const string RedirectUri = "https://media.example.org/api/v1/youtube/oauth/callback";

    public static readonly DateTimeOffset Noon = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    private readonly IServiceCollection _services = RecordingBuilder.Configure(new YouTubeAddon()).Services;
    private readonly Dictionary<Type, object> _instances = [];

    public AccountFixture()
    {
        Db = new FakeDatabase(Time);
        Db.Users.Add(User);
        Google = new FakeGoogle(Db);
        _services.AddSingleton<TimeProvider>(Time);
        _services.AddSingleton<IAddonTransactions>(Db);
        _services.AddSingleton(Db.Store);
        _services.AddSingleton(Db.Secrets);
        _services.AddSingleton<IAddonHttpClients>(new FakeHttpClients(Google));
        _services.AddSingleton<IAddonLocks>(Locks);
        _services.AddSingleton<IAddonJobScheduler>(Jobs);
        _services.AddSingleton<IAddonUsers>(new FakeUsers(Db));
        _services.AddSingleton<ILibraryQuery>(Libraries);
    }

    public Guid User { get; } = new("0193d0a0-0000-7000-8000-00000000000a");

    public FakeTimeProvider Time { get; } = new(Noon);

    public FakeDatabase Db { get; }

    public FakeGoogle Google { get; }

    public FakeLocks Locks { get; } = new();

    public FakeJobs Jobs { get; } = new();

    public FakeLibraries Libraries { get; } = new();

    public LogList Logs { get; } = new();

    public YouTubeAccountService Account => this.GetRequiredService<YouTubeAccountService>();

    public YouTubeSettingsService Settings => this.GetRequiredService<YouTubeSettingsService>();

    public YouTubeLinkStore Links => this.GetRequiredService<YouTubeLinkStore>();

    public YouTubeLinkedWrites Writes => this.GetRequiredService<YouTubeLinkedWrites>();

    public YouTubeMuteStore Mutes => this.GetRequiredService<YouTubeMuteStore>();

    public YouTubeSeenStore Seen => this.GetRequiredService<YouTubeSeenStore>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public object? GetService(Type serviceType)
    {
        if (_instances.TryGetValue(serviceType, out var known))
            return known;
        if (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(ILogger<>))
            return _instances[serviceType] = Activator.CreateInstance(typeof(Logger<>).MakeGenericType(serviceType.GenericTypeArguments), Logs)!;
        var descriptor = _services.LastOrDefault(d => d.ServiceType == serviceType);
        if (descriptor is null)
            return null;
        return _instances[serviceType] = descriptor.ImplementationInstance ?? descriptor.ImplementationFactory?.Invoke(this)
            ?? Create(descriptor.ImplementationType!);
    }

    public void StoreClient(string clientId = Client, string? secret = ClientSecret)
    {
        Db.Put(null, FakeDatabase.StoreArea, "oauth-client", JsonSerializer.Serialize(new { clientId }));
        if (secret is not null)
            Db.Put(null, FakeDatabase.SecretArea, "oauth-client-secret", secret);
    }

    /// <summary>Starts a link and returns its <c>state</c>.</summary>
    public async Task<string> StartAsync(Guid? userId = null)
    {
        var start = await Account.StartAsync(userId ?? User, RedirectUri, Ct);
        return Query(start.Value!.Url)["state"];
    }

    public async Task<string?> CallbackAsync(Guid? userId = null) => await Account.CallbackAsync(await StartAsync(userId), "code-1", null, Ct);

    /// <summary>Links the user with the stored client, storing the default one first when there is none.</summary>
    public async Task<YouTubeLink> LinkAsync(Guid? userId = null)
    {
        if (Db.Committed(null, FakeDatabase.StoreArea, "oauth-client") is null)
            StoreClient();
        Assert.Null(await CallbackAsync(userId));
        return (await StoredLinkAsync(userId))!;
    }

    public Task<YouTubeLink?> StoredLinkAsync(Guid? userId = null) => Links.GetAsync(userId ?? User, Ct);

    /// <summary>The access token kept in memory, without asking Google.</summary>
    public string? CachedToken => this.GetRequiredService<YouTubeTokenCache>().Find(User)?.Token;

    public void ForgetTokens() => this.GetRequiredService<YouTubeTokenCache>().ForgetAll();

    /// <summary>Runs <paramref name="action"/> once, between the read and the write of that row by somebody else.</summary>
    public void BeforeWriteOf(string name, Func<Task> action) => Db.BeforeWrite = async id =>
    {
        if (id.Name != name)
            return;
        Db.BeforeWrite = null;
        await action();
    };

    /// <summary>Starts <paramref name="competitor"/> while a transaction that has just written the row holds it, and lets that one go on once the competitor waits or is through.</summary>
    public void WhileHeld(string name, Func<Task> competitor) => Db.AfterWrite = async id =>
    {
        if (id.Name != name)
            return;
        Db.AfterWrite = null;
        Competitor = competitor();
        await Task.WhenAny(Db.Blocked, Competitor);
    };

    /// <summary>What <see cref="WhileHeld"/> started.</summary>
    public Task Competitor { get; private set; } = Task.CompletedTask;

    public static Dictionary<string, string> Query(string url) => new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
        .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);

    private object Create(Type type)
    {
        var constructor = Assert.Single(type.GetConstructors());
        return constructor.Invoke([.. constructor.GetParameters().Select(p => GetService(p.ParameterType)
            ?? throw new InvalidOperationException($"{type.Name} needs {p.ParameterType}, which nobody registered."))]);
    }
}

/// <summary>Google's token, revoke and channel endpoints; every request fails inside a transaction.</summary>
internal sealed class FakeGoogle(FakeDatabase db) : HttpMessageHandler
{
    private int _tokens;

    /// <summary><c>exchange</c>, <c>refresh</c>, <c>revoke &lt;token&gt;</c> and <c>channel</c> in order.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Runs before the answer to a request of that name.</summary>
    public Func<string, Task>? Before { get; set; }

    /// <summary>Sees the raw form of every request that has one.</summary>
    public Action<string>? OnForm { get; set; }

    public (HttpStatusCode Status, string Body)? TokenAnswer { get; set; }

    public HttpStatusCode RevokeStatus { get; set; } = HttpStatusCode.OK;

    public (HttpStatusCode Status, string Body) ChannelAnswer { get; set; } = (HttpStatusCode.OK, Channel(AccountFixture.OwnChannel, "My channel"));

    public static string Channel(string id, string title) => JsonSerializer.Serialize(new { items = new[] { new { id, snippet = new { title } } } });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.False(db.InTransaction, "A request to Google inside a transaction.");
        var raw = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        if (raw.Length > 0)
            OnForm?.Invoke(raw);
        var form = WebUtility.UrlDecode(raw);
        var name = request.RequestUri!.AbsoluteUri switch
        {
            YouTubeApi.TokenUrl => form.Contains("grant_type=refresh_token", StringComparison.Ordinal) ? "refresh" : "exchange",
            YouTubeApi.RevokeUrl => "revoke " + form["token=".Length..],
            _ => "channel",
        };
        lock (Requests)
            Requests.Add(name);
        if (Before is { } before)
            await before(name);
        if (name == "channel")
            return StubHandler.Text(ChannelAnswer.Status, ChannelAnswer.Body);
        if (name is not ("refresh" or "exchange"))
            return StubHandler.Text(RevokeStatus, "{}");
        if (TokenAnswer is { } answer)
            return StubHandler.Text(answer.Status, answer.Body);
        var number = Interlocked.Increment(ref _tokens);
        return StubHandler.Text(HttpStatusCode.OK, name == "refresh"
            ? $$"""{"access_token":"access-{{number}}","expires_in":3600}"""
            : $$"""{"access_token":"access-{{number}}","expires_in":3600,"refresh_token":"refresh-{{number}}"}""");
    }
}

/// <summary>One holder per lock name.</summary>
internal sealed class FakeLocks : IAddonLocks
{
    private readonly Dictionary<string, SemaphoreSlim> _locks = [];

    /// <summary>Done as soon as a caller has to wait.</summary>
    public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<IAsyncDisposable> AcquireAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        var gate = Gate(Assert.Single(keys));
        if (!gate.Wait(0, CancellationToken.None))
        {
            var wait = gate.WaitAsync(cancellationToken);
            Waiting.TrySetResult();
            await wait;
        }
        return new Held(gate);
    }

    public Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult<IAsyncDisposable?>(Gate(key).Wait(0, CancellationToken.None) ? new Held(Gate(key)) : null);

    private SemaphoreSlim Gate(string key)
    {
        lock (_locks)
            return _locks.TryGetValue(key, out var gate) ? gate : _locks[key] = new SemaphoreSlim(1, 1);
    }

    private sealed class Held(SemaphoreSlim gate) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            gate.Release();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class FakeJobs : IAddonJobScheduler
{
    public List<string> Queued { get; } = [];

    public Exception? Failure { get; set; }

    public Task<Guid> EnqueueAsync(string name, System.Text.Json.Nodes.JsonObject? parameters = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<Guid?> EnqueueIfIdleAsync(string name, CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
            return Task.FromException<Guid?>(Failure);
        Queued.Add(name);
        return Task.FromResult<Guid?>(Guid.Empty);
    }
}

internal sealed class FakeUsers(FakeDatabase db) : IAddonUsers
{
    public Task<AddonViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(db.Users.Contains(userId) ? new AddonViewer(userId, false) : null);
}

internal sealed class FakeLibraries : ILibraryQuery
{
    public List<LibrarySummary> Visible { get; } = [new(Guid.Empty, "YouTube", "youtube")];

    public Task<IReadOnlyList<LibrarySummary>> ListAsync(AddonViewer viewer, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<LibrarySummary>>(Visible);

    public Task<LibrarySummary?> GetAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>Every log line with its level.</summary>
internal sealed class LogList : ILoggerFactory, ILogger
{
    public List<string> Lines { get; } = [];

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Lines)
            Lines.Add($"{logLevel}: {formatter(state, exception)}{exception}");
    }

    public void Dispose()
    {
    }
}

/// <summary>A request on a named operation of the host.</summary>
internal sealed class FakeLegacyRequest(AccountFixture fixture, Guid? caller, string? body = null, params (string Name, string Value)[] query) : AddonLegacyRequest
{
    public override Guid? CallerId => caller;

    public override string BasePath => "";

    public override bool IsAdmin => false;

    public override string Language => "en";

    public override IServiceProvider Services => fixture;

    public override IReadOnlyDictionary<string, string> RouteValues { get; } = new Dictionary<string, string>();

    public override CancellationToken RequestAborted => TestContext.Current.CancellationToken;

    public override IReadOnlyList<string> GetQueryValues(string name) => [.. query.Where(q => q.Name == name).Select(q => q.Value)];

    public override ValueTask<T?> ReadJsonAsync<T>()
        where T : default => ValueTask.FromResult(body is null ? default : JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web));

    protected override string BuildAbsoluteUrl(string path) => "https://media.example.org" + path;
}
