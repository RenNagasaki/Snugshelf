using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>The two request backends over a scripted instance, the host's service list and a clock that only the test moves.</summary>
internal sealed class RequestRig
{
    private readonly ArrFixture _client;

    public RequestRig()
    {
        _client = new ArrFixture(Arr);
        var sender = new ArrRequestSender(Services.Proxy, _client.Api, _client.Budget, Log);
        Sonarr = new SonarrRequestBackend(Services.Proxy, _client.Loader, _client.Api, _client.Budget, sender);
        Radarr = new RadarrRequestBackend(Services.Proxy, _client.Loader, _client.Api, _client.Budget, sender);
    }

    public ScriptedArr Arr { get; } = new();

    public HostServices Services { get; } = new();

    public ListLogger Log { get; } = new();

    public SonarrRequestBackend Sonarr { get; }

    public RadarrRequestBackend Radarr { get; }

    public void Advance(double seconds) => _client.Clock.Advance(TimeSpan.FromSeconds(seconds));

    /// <summary>What the backend asks of <c>IAddonServices</c>; every other member is not supported.</summary>
    internal sealed class HostServices
    {
        public HostServices()
        {
            Proxy = DispatchProxy.Create<IAddonServices, Calls>();
            ((Calls)(object)Proxy).Owner = this;
        }

        public IAddonServices Proxy { get; }

        public string? ApiKey { get; set; } = ArrFixture.ApiKey;

        public bool Deleted { get; set; }

        public List<ServiceTargetRecord> Targets { get; } = [];

        public List<string> Asked { get; } = [];

        internal class Calls : DispatchProxy
        {
            public HostServices Owner { get; set; } = null!;

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                Owner.Asked.Add(targetMethod!.Name);
                return targetMethod.Name switch
                {
                    nameof(IAddonServices.ReadSecretAsync) => Answer(Owner.ApiKey),
                    nameof(IAddonServices.ListTargetsAsync) => Answer<IReadOnlyList<ServiceTargetRecord>>(Owner.Targets),
                    _ => throw new NotSupportedException(targetMethod.Name),
                };
            }

            private Task<T> Answer<T>(T value) =>
                Owner.Deleted ? Task.FromException<T>(new AddonServiceException(AddonServiceCodes.NotFound)) : Task.FromResult(value);
        }
    }

    /// <summary>Keeps every line with its exception.</summary>
    internal sealed class ListLogger : ILogger<ArrRequestSender>
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyList<string> Lines => [.. _lines];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Enqueue($"{logLevel}: {formatter(state, exception)} {exception}");
    }
}

/// <summary>
/// One Sonarr or Radarr: <see cref="Titles"/> are its movies or series, an add gives the id 9001 upwards. A route by method and
/// path (without query) goes before that. Every call is kept as method, path with query and body.
/// </summary>
internal sealed class ScriptedArr : HttpMessageHandler
{
    private readonly ConcurrentQueue<string> _calls = new();
    private readonly ConcurrentDictionary<string, Func<string?, CancellationToken, Task<HttpResponseMessage>>> _routes = new(StringComparer.Ordinal);

    public JsonArray Titles { get; } = [];

    public IReadOnlyList<string> Calls => [.. _calls];

    public void ForgetCalls() => _calls.Clear();

    public void On(string call, string body, HttpStatusCode status = HttpStatusCode.OK) => On(call, (_, _) => Task.FromResult(Json(body, status)));

    public void On(string call, Func<string?, CancellationToken, Task<HttpResponseMessage>> answer) => _routes[call] = answer;

    /// <summary>The call never answers. The task completes when it has arrived; <paramref name="before"/> runs just before.</summary>
    public Task Stall(string call, Action<string?>? before = null)
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        On(call, async (body, token) =>
        {
            before?.Invoke(body);
            arrived.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("Unreachable.");
        });
        return arrived.Task;
    }

    public void Forget(string call) => _routes.TryRemove(call, out _);

    public JsonObject Add(string? body)
    {
        var title = JsonNode.Parse(body!)!.AsObject();
        title["id"] = 9001 + Titles.Count;
        Titles.Add(title.DeepClone());
        return title;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var uri = request.RequestUri!;
        _calls.Enqueue($"{request.Method} {uri.PathAndQuery}{(body is null ? "" : " " + body)}");
        var call = $"{request.Method} {uri.AbsolutePath}";
        if (_routes.TryGetValue(call, out var answer))
            return await answer(body, cancellationToken);
        return call switch
        {
            "GET /api/v3/movie" or "GET /api/v3/series" => Json(Titles.ToJsonString()),
            "POST /api/v3/movie" or "POST /api/v3/series" => Json(Add(body).ToJsonString(), HttpStatusCode.Created),
            "PUT /api/v3/movie/editor" or "PUT /api/v3/series/editor" or "PUT /api/v3/episode/monitor" or "POST /api/v3/seasonpass"
                or "POST /api/v3/command" => new HttpResponseMessage(HttpStatusCode.OK),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
