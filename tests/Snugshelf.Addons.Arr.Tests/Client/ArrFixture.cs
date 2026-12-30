using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>The client over a fake *arr and a clock that only the test moves.</summary>
internal sealed class ArrFixture
{
    public const string ApiKey = "k3y-0123456789abcdef";

    public ArrFixture(HttpMessageHandler? handler = null)
    {
        Context = new AddonContext("snugshelf.arr", "0.1.0", AppContext.BaseDirectory, NullLoggerFactory.Instance, Clock);
        Http = new FakeHttpClients(handler ?? Handler);
        Api = new ArrApi(Http, Context);
        Budget = new ArrBudget(Context);
        Loader = new ArrEntryLoader(Api);
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));

    public ArrHandler Handler { get; } = new();

    public AddonContext Context { get; }

    public FakeHttpClients Http { get; }

    public ArrApi Api { get; }

    public ArrBudget Budget { get; }

    public ArrEntryLoader Loader { get; }

    public static ArrConnection Radarr { get; } = new(ArrKind.Radarr, new Uri("http://arr.example.org/radarr/"), ApiKey);

    public static ArrConnection Sonarr { get; } = new(ArrKind.Sonarr, new Uri("http://arr.example.org/sonarr/"), ApiKey);

    public static ServiceRecord Service(string kind, ArrServiceSettings? settings = null, string baseUrl = "http://arr.example.org") =>
        new(Guid.Parse("0193a000-0000-7000-8000-000000000001"), kind, "Main", baseUrl, (settings ?? new ArrServiceSettings()).Write(),
            [ServiceRules.RequestBackend, ServiceRules.MediaManager], true, true, 1);

    public static string Answer(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "arr", file));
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

/// <summary>Answers by path (without query) and keeps every request; an unknown path is 404.</summary>
internal sealed class ArrHandler : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<ArrRequest> _requests = new();

    public IReadOnlyList<ArrRequest> Requests => [.. _requests];

    public ArrHandler On(string path, string body, HttpStatusCode status = HttpStatusCode.OK) =>
        On(path, () => new HttpResponseMessage(status) { Content = new StringContent(body) });

    public ArrHandler On(string path, Func<HttpResponseMessage> answer)
    {
        _routes[path] = answer;
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var uri = request.RequestUri!;
        _requests.Enqueue(new ArrRequest($"{request.Method} {uri.PathAndQuery}", body, string.Join(',', request.Headers.GetValues("X-Api-Key"))));
        return _routes.TryGetValue(uri.AbsolutePath, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}

internal sealed record ArrRequest(string Line, string? Body, string ApiKey);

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

/// <summary>A body that starts with <c>[</c> and then fails with <paramref name="cut"/>, or never goes on without one.</summary>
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
            buffer.Span[0] = (byte)'[';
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
