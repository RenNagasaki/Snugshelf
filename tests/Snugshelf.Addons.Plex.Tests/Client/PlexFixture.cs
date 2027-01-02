using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Settings;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>What both halves of the addon share, over any handler and a clock only the test moves.</summary>
internal sealed class PlexFixture
{
    public const string Token = "synthetic-owner-token-0001";

    public static readonly Uri Server = new("http://plex.example.org:32400/");

    public PlexFixture(HttpMessageHandler? handler = null, TimeSpan? retryDelay = null, TimeSpan? fireAtOnce = null)
    {
        Clock = new TestClock { FireAtOnce = fireAtOnce ?? TimeSpan.Zero };
        Context = new AddonContext("snugshelf.plex", "0.1.0", AppContext.BaseDirectory, NullLoggerFactory.Instance, Clock);
        Http = new FakeHttpClients(handler ?? Handler);
        Client = new PlexClient(Http, new FakeSettings(retryDelay ?? TimeSpan.FromSeconds(2)), Context);
        Budget = new PlexBudget(Context);
        Connections = new PlexConnectionCache(Context);
        Guids = new PlexGuidCache(Context);
        Identity = new PlexClientIdentity(Store);
    }

    public TestClock Clock { get; }

    public StubHandler Handler { get; } = new();

    public AddonContext Context { get; }

    public FakeHttpClients Http { get; }

    public PlexClient Client { get; }

    public PlexBudget Budget { get; }

    public PlexConnectionCache Connections { get; }

    public PlexGuidCache Guids { get; }

    public FakeStore Store { get; } = new();

    public PlexClientIdentity Identity { get; }

    public static string Answer(params string[] parts) => File.ReadAllText(Path.Combine([AppContext.BaseDirectory, "fixtures", "plex", .. parts]));
}

/// <summary>The host's clients over one handler, a new client per call like the host.</summary>
internal sealed class FakeHttpClients(HttpMessageHandler handler) : IAddonHttpClients
{
    private readonly ConcurrentQueue<(string Name, HttpClient Client)> _created = new();

    public IReadOnlyList<(string Name, HttpClient Client)> Created => [.. _created];

    public HttpClient Create(string name)
    {
        var client = new HttpClient(handler, disposeHandler: false);
        _created.Enqueue((name, client));
        return client;
    }
}

internal sealed class FakeSettings(TimeSpan retryDelay) : IAddonSettings
{
    public T Get<T>(string name) => name == "retry-delay"
        ? (T)(object)retryDelay
        : throw new ArgumentException($"Setting '{name}' is not registered.", nameof(name));
}

internal sealed record StubRequest(string Method, string Url, IReadOnlyDictionary<string, string> Headers, string? Body);

/// <summary>Answers by host and path in the order given, the last answer stays; anything else is 404. Keeps every request.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<Func<HttpResponseMessage>>> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<StubRequest> _requests = new();

    public IReadOnlyList<StubRequest> Requests => [.. _requests];

    public StubHandler On(string hostAndPath, string body, HttpStatusCode status = HttpStatusCode.OK) =>
        On(hostAndPath, () => new HttpResponseMessage(status) { Content = new StringContent(body) });

    public StubHandler On(string hostAndPath, Func<HttpResponseMessage> answer)
    {
        _routes.GetOrAdd(hostAndPath, _ => new()).Enqueue(answer);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(',', h.Value), StringComparer.Ordinal);
        _requests.Enqueue(new StubRequest(request.Method.Method, request.RequestUri!.AbsoluteUri, headers, body));
        if (!_routes.TryGetValue(request.RequestUri.Host + request.RequestUri.AbsolutePath, out var answers) || !answers.TryPeek(out var answer))
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        if (answers.Count > 1)
            answers.TryDequeue(out _);
        return answer();
    }
}

/// <summary>Takes every request and never answers; it ends only with the token of the request.</summary>
internal sealed class SilentHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("Unreachable.");
    }
}

/// <summary>Every request fails with <paramref name="failure"/>.</summary>
internal sealed class FailingHandler(Exception failure) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromException<HttpResponseMessage>(failure);
}

/// <summary>A body that starts with an opening brace and then fails with <paramref name="cut"/>, or never goes on without one.</summary>
internal sealed class BrokenBody(Exception? cut) : Stream
{
    private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _begun;

    /// <summary>Completes when the reader has the first byte and asks for more.</summary>
    public Task Waiting => _waiting.Task;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public HttpResponseMessage Answer(HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StreamContent(this) };

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!_begun)
        {
            _begun = true;
            buffer.Span[0] = (byte)'{';
            return 1;
        }
        _waiting.TrySetResult();
        if (cut is not null)
            throw cut;
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return 0;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
