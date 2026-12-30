using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>The media managers over fake instances <c>one</c>, <c>two</c>, ... and a clock that only the test moves.</summary>
internal sealed class ManagerFixture
{
    public const string One = "one";

    public const string Two = "two";

    public ManagerFixture()
    {
        var arr = new ArrFixture(Arr);
        Clock = Arr.Clock = Services.Clock = arr.Clock;
        var opener = new ArrServiceOpener(Services);
        Ownership = new ArrOwnershipService(Services, opener, arr.Api, arr.Loader, arr.Budget, NullLogger<ArrOwnershipService>.Instance);
        Dates = new ArrDateAdded(opener, arr.Api, arr.Budget, NullLogger<ArrDateAdded>.Instance);
        Sonarr = new SonarrMediaManager(opener, arr.Api, arr.Budget, Ownership, Dates);
        Radarr = new RadarrMediaManager(opener, arr.Api, arr.Budget, Ownership, Dates);
    }

    public TimedArr Arr { get; } = new();

    public FakeServices Services { get; } = new();

    public FakeTimeProvider Clock { get; }

    public ArrOwnershipService Ownership { get; }

    public ArrDateAdded Dates { get; }

    public SonarrMediaManager Sonarr { get; }

    public RadarrMediaManager Radarr { get; }

    public static Guid IdOf(string name) => Guid.Parse($"0193a000-0000-7000-8000-{(name == One ? 1 : 2):D12}");

    public static ServiceRecord Service(string kind, string name = One, ArrServiceSettings? settings = null) =>
        ArrFixture.Service(kind, settings, $"http://{name}") with { Id = IdOf(name), Name = name };

    /// <summary>Moves the clock once <paramref name="pending"/> requests wait for their answer.</summary>
    public async Task AdvanceAsync(int pending, TimeSpan by)
    {
        await Arr.WaitForPendingAsync(pending);
        Clock.Advance(by);
    }
}

/// <summary>Answers by instance, method, path and query, after a delay on the fake clock; an unknown request is 404.</summary>
internal sealed class TimedArr : HttpMessageHandler
{
    public static readonly TimeSpan Never = Timeout.InfiniteTimeSpan;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (HttpStatusCode Status, string Body, TimeSpan Delay)> _routes = new(StringComparer.Ordinal);
    private readonly List<(string Line, string? Body)> _requests = [];
    private readonly HashSet<string> _read = new(StringComparer.Ordinal);
    private readonly List<(DateTimeOffset Due, CancellationToken Token)> _waiting = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeTimeProvider Clock { get; set; } = null!;

    /// <summary>Every request as <c>one GET /api/v3/movie</c>, in the order of arrival.</summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_gate)
                return [.. _requests.Select(r => r.Line)];
        }
    }

    public string? BodyOf(string line)
    {
        lock (_gate)
            return _requests.Single(r => r.Line == line).Body;
    }

    public string? LastBodyOf(string line)
    {
        lock (_gate)
            return _requests.Last(r => r.Line == line).Body;
    }

    public TimedArr On(string line, string body = "", TimeSpan delay = default, HttpStatusCode status = HttpStatusCode.OK)
    {
        lock (_gate)
            _routes[line] = (status, body, delay);
        return this;
    }

    public Task WaitForPendingAsync(int count) =>
        WaitAsync(() => _waiting.Count(w => w.Due > Clock.GetUtcNow() && !w.Token.IsCancellationRequested) >= count);

    /// <summary>Waits until the addon is done with the answers to <paramref name="lines"/>, so moving the clock cannot end them.</summary>
    public Task WaitForReadAsync(params string[] lines) => WaitAsync(() => lines.All(_read.Contains));

    public void ForgetRead()
    {
        lock (_gate)
            _read.Clear();
    }

    private async Task WaitAsync(Func<bool> reached)
    {
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                if (reached())
                    return;
                changed = _changed.Task;
            }
            await changed.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var line = $"{request.RequestUri!.Host} {request.Method} {request.RequestUri.PathAndQuery}";
        (HttpStatusCode Status, string Body, TimeSpan Delay) answer;
        Task delay;
        lock (_gate)
        {
            _requests.Add((line, body));
            answer = _routes.TryGetValue(line, out var known) ? known : (HttpStatusCode.NotFound, "", TimeSpan.Zero);
            delay = Task.Delay(answer.Delay, Clock, cancellationToken);
            if (answer.Delay != TimeSpan.Zero)
                _waiting.Add((answer.Delay == Never ? DateTimeOffset.MaxValue : Clock.GetUtcNow() + answer.Delay, cancellationToken));
            SignalChange();
        }
        await delay;
        return new HttpResponseMessage(answer.Status) { Content = new TrackedContent(answer.Body, () => MarkRead(line)) };
    }

    private void MarkRead(string line)
    {
        lock (_gate)
        {
            _read.Add(line);
            SignalChange();
        }
    }

    private void SignalChange()
    {
        var changed = _changed;
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        changed.SetResult();
    }

    /// <summary>The client disposes an answer once it has read it.</summary>
    private sealed class TrackedContent(string body, Action read) : StringContent(body)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            read();
        }
    }
}

/// <summary>The host's service rows: keys (<c>null</c> = unreadable, <see cref="Deleted"/> = no such row) and libraries.</summary>
internal sealed class FakeServices : IAddonServices
{
    public FakeTimeProvider Clock { get; set; } = null!;

    public Dictionary<Guid, string?> Keys { get; } = new()
    {
        [ManagerFixture.IdOf(ManagerFixture.One)] = ArrFixture.ApiKey,
        [ManagerFixture.IdOf(ManagerFixture.Two)] = ArrFixture.ApiKey,
    };

    public HashSet<Guid> Deleted { get; } = [];

    public TimeSpan KeyDelay { get; set; }

    public List<ServiceLibrary> Libraries { get; } =
    [
        new(Guid.Parse("0193a000-0000-7000-8000-0000000000a1"), "movie", ["/media/movies"]),
        new(Guid.Parse("0193a000-0000-7000-8000-0000000000a2"), "series", ["/media/tv"]),
        new(Guid.Parse("0193a000-0000-7000-8000-0000000000a3"), null, ["/media/clips"]),
    ];

    public int LibraryReads { get; private set; }

    public int KeyReads { get; private set; }

    public async Task<string?> ReadSecretAsync(Guid id, CancellationToken cancellationToken)
    {
        KeyReads++;
        await Task.Delay(KeyDelay, Clock, cancellationToken);
        return Deleted.Contains(id) ? throw new AddonServiceException(AddonServiceCodes.NotFound) : Keys[id];
    }

    public Task<IReadOnlyList<ServiceLibrary>> ListLibrariesAsync(CancellationToken cancellationToken)
    {
        LibraryReads++;
        return Task.FromResult<IReadOnlyList<ServiceLibrary>>(Libraries);
    }

    public Task<IReadOnlyList<ServiceRecord>> ListAsync(string? kind, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ServiceRecord?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ServiceRecord> CreateAsync(ServiceInput input, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ServiceRecord> UpdateAsync(Guid id, ServiceInput input, long expectedVersion, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<string> IssueWebhookSecretAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<ServiceTargetRecord>> ListTargetsAsync(Guid serviceId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ServiceTargetRecord> CreateTargetAsync(Guid serviceId, ServiceTargetInput input, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ServiceTargetRecord> UpdateTargetAsync(Guid serviceId, Guid targetId, ServiceTargetInput input, long expectedVersion,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task DeleteTargetAsync(Guid serviceId, Guid targetId, CancellationToken cancellationToken) => throw new NotSupportedException();
}
