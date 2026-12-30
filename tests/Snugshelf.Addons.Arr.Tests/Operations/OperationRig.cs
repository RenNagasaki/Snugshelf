using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>The whole addon as registered, over fake host services; an operation is called by its id like the host does.</summary>
internal sealed class OperationRig : IServiceProvider
{
    /// <summary>The options the host reads bodies and writes answers with.</summary>
    private static readonly JsonSerializerOptions HostJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    public static readonly Guid Admin = Id(900);

    private readonly ClientRegistrationTests.RecordingBuilder _registered;
    private readonly Dictionary<Type, object> _singletons = [];

    public OperationRig()
    {
        var builder = DispatchProxy.Create<IFirstPartyBuilder, ClientRegistrationTests.RecordingBuilder>();
        new ArrAddon().Configure(builder);
        _registered = (ClientRegistrationTests.RecordingBuilder)(object)builder;
        var client = new ArrFixture(Arr);
        Arr.Clock = client.Clock;
        Host = new FakeServiceHost(client.Clock.GetUtcNow());
        _singletons[typeof(AddonContext)] = client.Context;
        _singletons[typeof(IAddonHttpClients)] = client.Http;
        _singletons[typeof(IAddonServices)] = Host;
        _singletons[typeof(IRequestBackendEvents)] = Events;
        _singletons[typeof(IMediaManagerEvents)] = Events;
        Answers("one", "radarr", "movie");
        Answers("two", "sonarr", "series");
    }

    /// <summary><c>one</c> answers as Radarr, <c>two</c> as Sonarr.</summary>
    public TimedArr Arr { get; } = new();

    public FakeServiceHost Host { get; }

    public RecordedEvents Events { get; } = new();

    public ConcurrentQueue<string> Log { get; } = new();

    public static Guid Id(int number) => Guid.Parse($"0193a000-0000-7000-8000-{number:D12}");

    /// <summary>Expected JSON written over several lines.</summary>
    public static string OneLine(string lines) => lines.ReplaceLineEndings("");

    /// <summary>The answer as <c>status json</c>, <c>201 location json</c> or <c>status code[.variant] [name=value]</c>.</summary>
    public async Task<string> CallAsync(string operation, string? body = null, Guid? caller = null, params (string Name, Guid Value)[] route)
    {
        var handler = (Func<AddonLegacyRequest, Task<AddonResult>>)_registered.Calls
            .Single(c => c.Method == nameof(IFirstPartyBuilder.HandleLegacy) && (string)c.Arguments[0]! == operation).Arguments[1]!;
        return await handler(new Request(this, body, caller, route.ToDictionary(r => r.Name, r => r.Value.ToString()))) switch
        {
            AddonJsonResult json => $"{json.StatusCode} {JsonSerializer.Serialize(json.Value, json.Value.GetType(), HostJson)}",
            AddonCreatedResult created => $"201 {created.Path} {JsonSerializer.Serialize(created.Value, created.Value.GetType(), HostJson)}",
            AddonStatusResult status => $"{status.StatusCode}",
            AddonProblemResult problem => $"{problem.StatusCode} {problem.Code}{(problem.Variant is null ? "" : "." + problem.Variant)}"
                + string.Concat((problem.Arguments ?? new Dictionary<string, object?>()).Select(a => $" {a.Key}={a.Value}")) + problem.Detail,
            var other => throw new InvalidOperationException(other.GetType().Name),
        };
    }

    public Task<string> AdminAsync(string operation, string? body = null, params (string Name, Guid Value)[] route) => CallAsync(operation, body, Admin, route);

    public object? GetService(Type serviceType)
    {
        if (_singletons.TryGetValue(serviceType, out var known))
            return known;
        object? made = null;
        if (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(ILogger<>))
            made = Activator.CreateInstance(typeof(QueueLogger<>).MakeGenericType(serviceType.GenericTypeArguments), Log);
        else if (_registered.Services.SingleOrDefault(s => s.ServiceType == serviceType) is { ImplementationType: { } type })
            made = ActivatorUtilities.CreateInstance(this, type);
        if (made is not null)
            _singletons[serviceType] = made;
        return made;
    }

    private void Answers(string instance, string app, string entries)
    {
        foreach (var (path, file) in new[]
        {
            ("qualityprofile", "qualityprofile"), ("rootfolder", "rootfolder"), ("tag", "tag"), ("system/status", "system-status"), (entries, entries),
        })
            Arr.On($"{instance} GET /api/v3/{path}", ArrFixture.Answer($"{app}-{file}.json"));
    }

    private sealed class Request(OperationRig rig, string? body, Guid? caller, IReadOnlyDictionary<string, string> route) : AddonLegacyRequest
    {
        public override Guid? CallerId => caller;

        public override bool IsAdmin => caller is not null;

        public override string BasePath => "/base";

        public override IReadOnlyDictionary<string, string> RouteValues => route;

        public override string Language => "en";

        public override IServiceProvider Services => rig;

        public override CancellationToken RequestAborted => TestContext.Current.CancellationToken;

        public override IReadOnlyList<string> GetQueryValues(string name) => [];

        public override ValueTask<T?> ReadJsonAsync<T>() where T : default =>
            ValueTask.FromResult(body is null or "null" ? default : JsonSerializer.Deserialize<T>(body, HostJson));

        protected override string BuildAbsoluteUrl(string path) => throw new NotSupportedException();
    }

    private sealed class QueueLogger<T>(ConcurrentQueue<string> lines) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{formatter(state, exception)} {exception}");
    }
}

/// <summary>What the addon reported, in order.</summary>
internal sealed class RecordedEvents : IRequestBackendEvents, IMediaManagerEvents
{
    public List<string> Lines { get; } = [];

    public void QueueChanged(Guid serviceId) => Lines.Add($"queue {serviceId}");

    public void HoldingsChanged(Guid serviceId) => Lines.Add($"holdings {serviceId}");

    public void FoldersChanged(Guid serviceId, IReadOnlyList<string> localFolders) => Lines.Add($"folders {serviceId} {string.Join('|', localFolders)}");
}

/// <summary>Service and target rows with the versions, conflicts and refusals of the host.</summary>
internal sealed class FakeServiceHost(DateTimeOffset now) : IAddonServices
{
    private int _next = 100;
    private int _secrets;

    public List<ServiceRecord> Services { get; } = [];

    public Dictionary<Guid, string?> Keys { get; } = [];

    public List<ServiceTargetRecord> Targets { get; } = [];

    public List<ServiceLibrary> Libraries { get; } =
    [
        new(OperationRig.Id(801), ServiceRules.Movie, ["/media/movies"]),
        new(OperationRig.Id(802), ServiceRules.Series, ["/media/tv"]),
        new(OperationRig.Id(803), null, ["/media/clips"]),
    ];

    /// <summary>Every call by member name, reads included.</summary>
    public List<string> Calls { get; } = [];

    public List<ServiceSecretAudit> Audits { get; } = [];

    /// <summary>Runs before a write looks at its row: another caller's change, or a refusal by throwing.</summary>
    public Action? BeforeWrite { get; set; }

    public ServiceRecord Add(int number, string kind, string name, string baseUrl, string settings = """{"pathMappings":[],"removeEntryAfterDelete":false}""")
    {
        var row = Row(OperationRig.Id(number), new ServiceInput(kind, name, baseUrl, settings, ArrFixture.ApiKey));
        Services.Add(row);
        Keys[row.Id] = ArrFixture.ApiKey;
        return row;
    }

    public ServiceTargetRecord AddTarget(int number, ServiceRecord service, string name, string settings, string quality = ServiceRules.Standard, bool isDefault = false)
    {
        var content = service.Kind == ArrNames.Radarr ? ServiceRules.Movie : ServiceRules.Series;
        var row = Row(OperationRig.Id(number), service.Id, new ServiceTargetInput(content, name, quality, isDefault, settings));
        Targets.Add(row);
        return row;
    }

    /// <summary>Another caller changes the row, which raises its version.</summary>
    public void Change(Guid id, Func<ServiceRecord, ServiceRecord> change)
    {
        var index = IndexOf(id);
        Services[index] = change(Services[index]) with { Version = Services[index].Version + 1 };
    }

    public Task<IReadOnlyList<ServiceRecord>> ListAsync(string? kind, CancellationToken cancellationToken)
    {
        Calls.Add("List");
        return Task.FromResult<IReadOnlyList<ServiceRecord>>([.. Services.Where(s => kind is null || s.Kind == kind)]);
    }

    public Task<ServiceRecord?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        Calls.Add("Get");
        return Task.FromResult(Services.SingleOrDefault(s => s.Id == id));
    }

    public Task<ServiceCreated> CreateAsync(ServiceInput input, ServiceSecretAudit audit, CancellationToken cancellationToken)
    {
        Write("Create");
        var row = Row(OperationRig.Id(_next++), input);
        Services.Add(row);
        Keys[row.Id] = input.Secret;
        Audits.Add(audit);
        return Task.FromResult(new ServiceCreated(row, $"secret-{++_secrets}"));
    }

    public Task<ServiceRecord> UpdateAsync(Guid id, ServiceInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        Write("Update");
        var index = IndexOf(id);
        if (Services[index].Version != expectedVersion)
            throw new AddonServiceException(AddonServiceCodes.Conflict);
        if (input.Secret is not null)
            Keys[id] = input.Secret;
        Services[index] = Services[index] with { Name = input.Name, BaseUrl = input.BaseUrl, SettingsJson = input.SettingsJson, Version = expectedVersion + 1 };
        return Task.FromResult(Services[index]);
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        Write("Delete");
        Services.RemoveAt(IndexOf(id));
        Targets.RemoveAll(t => t.ServiceId == id);
        return Task.CompletedTask;
    }

    public Task<string?> ReadSecretAsync(Guid id, CancellationToken cancellationToken)
    {
        Calls.Add("ReadSecret");
        IndexOf(id);
        return Task.FromResult(Keys[id]);
    }

    public Task<string> IssueWebhookSecretAsync(Guid id, ServiceSecretAudit audit, CancellationToken cancellationToken)
    {
        Write("IssueWebhookSecret");
        IndexOf(id);
        Audits.Add(audit);
        return Task.FromResult($"secret-{++_secrets}");
    }

    public Task<IReadOnlyList<ServiceLibrary>> ListLibrariesAsync(CancellationToken cancellationToken)
    {
        Calls.Add("ListLibraries");
        return Task.FromResult<IReadOnlyList<ServiceLibrary>>(Libraries);
    }

    public Task<IReadOnlyList<ServiceTargetRecord>> ListTargetsAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        Calls.Add("ListTargets");
        IndexOf(serviceId);
        return Task.FromResult<IReadOnlyList<ServiceTargetRecord>>([.. Targets.Where(t => t.ServiceId == serviceId)]);
    }

    public Task<ServiceTargetRecord> CreateTargetAsync(Guid serviceId, ServiceTargetInput input, CancellationToken cancellationToken)
    {
        Write("CreateTarget");
        IndexOf(serviceId);
        var row = Row(OperationRig.Id(_next++), serviceId, input);
        Targets.Add(row);
        return Task.FromResult(row);
    }

    public Task<ServiceTargetRecord> UpdateTargetAsync(Guid serviceId, Guid targetId, ServiceTargetInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        Write("UpdateTarget");
        var index = Targets.FindIndex(t => t.Id == targetId && t.ServiceId == serviceId);
        if (index < 0)
            throw new AddonServiceException(AddonServiceCodes.NotFound);
        if (Targets[index].Version != expectedVersion)
            throw new AddonServiceException(AddonServiceCodes.Conflict);
        Targets[index] = Row(targetId, serviceId, input) with { Version = expectedVersion + 1 };
        return Task.FromResult(Targets[index]);
    }

    public Task DeleteTargetAsync(Guid serviceId, Guid targetId, CancellationToken cancellationToken)
    {
        Write("DeleteTarget");
        return Targets.RemoveAll(t => t.Id == targetId && t.ServiceId == serviceId) == 1
            ? Task.CompletedTask
            : throw new AddonServiceException(AddonServiceCodes.NotFound);
    }

    public Task<ServiceRecord> CreateAsync(ServiceInput input, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<string> IssueWebhookSecretAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    private ServiceRecord Row(Guid id, ServiceInput input) =>
        new(id, input.Kind, input.Name, input.BaseUrl, input.SettingsJson, [ServiceRules.RequestBackend, ServiceRules.MediaManager], input.Secret is not null, true, 0)
        {
            CreatedAt = now,
        };

    private ServiceTargetRecord Row(Guid id, Guid serviceId, ServiceTargetInput input) =>
        new(id, serviceId, input.ContentKind, input.Name, input.Quality, input.IsDefault, input.SettingsJson, 0) { CreatedAt = now };

    private void Write(string call)
    {
        Calls.Add(call);
        BeforeWrite?.Invoke();
    }

    private int IndexOf(Guid id)
    {
        var index = Services.FindIndex(s => s.Id == id);
        return index >= 0 ? index : throw new AddonServiceException(AddonServiceCodes.NotFound);
    }
}
