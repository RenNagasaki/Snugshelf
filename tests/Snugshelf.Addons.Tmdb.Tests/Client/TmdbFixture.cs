using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Settings;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>The client, the images and the metadata provider over a fake TMDB; retry waits cost no time.</summary>
internal sealed class TmdbFixture
{
    public TmdbFixture(string key = "v3key", TimeSpan? retryDelay = null, HttpMessageHandler? handler = null, ILoggerFactory? logs = null,
        TimeSpan? fireAtOnce = null)
    {
        Clock = new TestClock { FireAtOnce = fireAtOnce ?? TimeSpan.FromSeconds(4) };
        Context = new AddonContext("snugshelf.tmdb", "0.1.0", AppContext.BaseDirectory, logs ?? NullLoggerFactory.Instance, Clock);
        Http = new FakeHttpClients(handler ?? Handler);
        Client = new TmdbClient(Http, new FakeSettings(key, retryDelay ?? TimeSpan.Zero), Context);
        Budget = new TmdbBudget(Context);
        Images = new TmdbImages(Http, Budget);
        Provider = new TmdbMetadataProvider(Client, Images, Budget);
    }

    public TestClock Clock { get; }

    public StubHandler Handler { get; } = new();

    public AddonContext Context { get; }

    public FakeHttpClients Http { get; }

    public TmdbClient Client { get; }

    public TmdbBudget Budget { get; }

    public TmdbImages Images { get; }

    public TmdbMetadataProvider Provider { get; }
}

/// <summary>The host's clients over one handler, a new client per call like the host.</summary>
internal sealed class FakeHttpClients(HttpMessageHandler handler) : IAddonHttpClients
{
    private readonly ConcurrentQueue<string> _names = new();

    public IReadOnlyList<string> Names => [.. _names];

    public HttpClient Create(string name)
    {
        _names.Enqueue(name);
        return new HttpClient(handler, disposeHandler: false);
    }
}

internal sealed class FakeSettings(string key, TimeSpan retryDelay) : IAddonSettings
{
    public T Get<T>(string name) => (T)(object)(name switch
    {
        "api-key" => key,
        "retry-delay" => retryDelay,
        _ => throw new ArgumentException($"Setting '{name}' is not registered.", nameof(name)),
    });
}

/// <summary>Answers per path (without query) in the order given, the last answer stays; an unknown path is 404.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Queue<Func<HttpResponseMessage>>> _routes = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public StubHandler On(string path, string body, HttpStatusCode status = HttpStatusCode.OK) =>
        On(path, () => new HttpResponseMessage(status) { Content = new StringContent(body) });

    public StubHandler On(string path, Func<HttpResponseMessage> answer)
    {
        if (!_routes.TryGetValue(path, out var queue))
            _routes[path] = queue = new Queue<Func<HttpResponseMessage>>();
        queue.Enqueue(answer);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (!_routes.TryGetValue(request.RequestUri!.AbsolutePath, out var queue))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        return Task.FromResult((queue.Count > 1 ? queue.Dequeue() : queue.Peek())());
    }
}

/// <summary>Takes every request and never answers; it ends only with the token of the request.</summary>
internal sealed class SilentHandler : HttpMessageHandler
{
    private readonly SemaphoreSlim _arrived = new(0);

    /// <summary>Completes when the next request has arrived.</summary>
    public Task NextRequestAsync(CancellationToken cancellationToken) => _arrived.WaitAsync(cancellationToken);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _arrived.Release();
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("Unreachable.");
    }
}

/// <summary>Keeps every line of every level with its exception.</summary>
internal sealed class RecordingLogs : ILoggerFactory, ILogger
{
    public List<(LogLevel Level, string Text)> Lines { get; } = [];

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Lines.Add((logLevel, formatter(state, exception) + exception));

    public void Dispose()
    {
    }
}
