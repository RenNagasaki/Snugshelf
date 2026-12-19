using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Snugshelf.Core.Events;
using Snugshelf.Server.Api;

namespace Snugshelf.Server.Events;

/// <summary>
/// Verteilt Client-Events an die offenen Event-Streams (ARCHITECTURE §7 „SSE hinter Proxys“). Jedes Event bekommt eine
/// ID <c>{Version}-{Boot}-{Nummer}</c> und liegt in einem Ringpuffer, aus dem eine Wiederaufnahme per
/// <c>Last-Event-ID</c> nachliefert. Ist die ID unbekannt (anderer Boot, Puffer übergelaufen), kommt <c>resync</c>,
/// stammt sie von einer anderen Server-Version, vorher <c>server-updated</c>. Die Sichtbarkeit prüft
/// <see cref="IEventVisibility"/> für jedes Event und jeden Empfänger.
/// </summary>
public sealed partial class EventHub : IDisposable
{
    public const int DefaultBufferCapacity = 1000;

    /// <summary>So viele Events darf ein Stream zurückliegen, dann wird er geschlossen (der Client nimmt wieder auf).</summary>
    public const int DefaultConnectionCapacity = 256;

    private readonly IEventVisibility _visibility;
    private readonly ISystemInfo _systemInfo;
    private readonly ILogger<EventHub> _logger;
    private readonly int _bufferCapacity;
    private readonly int _connectionCapacity;
    private readonly IDisposable _subscription;
    private readonly Lock _lock = new();
    private readonly Queue<BufferedEvent> _buffer = new();
    private readonly HashSet<EventConnection> _connections = [];
    private long _lastSequence;

    public EventHub(IEventBus bus, IEventVisibility visibility, ISystemInfo systemInfo, ILogger<EventHub> logger)
        : this(bus, visibility, systemInfo, logger, BuildVersion(), DefaultBufferCapacity, DefaultConnectionCapacity)
    {
    }

    internal EventHub(IEventBus bus, IEventVisibility visibility, ISystemInfo systemInfo, ILogger<EventHub> logger,
        string buildVersion, int bufferCapacity, int connectionCapacity)
    {
        ArgumentNullException.ThrowIfNull(bus);
        _visibility = visibility;
        _systemInfo = systemInfo;
        _logger = logger;
        _bufferCapacity = bufferCapacity;
        _connectionCapacity = connectionCapacity;
        VersionTag = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(buildVersion)))[..8];
        BootId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        _subscription = bus.Subscribe<IClientEvent>(Publish);
    }

    /// <summary>Kurzform der Build-Version (inkl. Commit), Teil jeder Event-ID.</summary>
    public string VersionTag { get; }

    /// <summary>Neu bei jedem Start. Eine ID mit anderer Boot-ID ist unbekannt.</summary>
    public string BootId { get; }

    public int ConnectionCount
    {
        get
        {
            lock (_lock)
                return _connections.Count;
        }
    }

    /// <summary>
    /// Öffnet einen Stream. Die Nachlieferung aus dem Puffer und die Anmeldung für neue Events geschehen unter
    /// demselben Lock wie <see cref="Publish"/>, so geht dazwischen keins verloren und keins kommt doppelt.
    /// </summary>
    public EventConnection Connect(EventSubscriber subscriber, string? lastEventId)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        var connection = new EventConnection(this, subscriber, _connectionCapacity);
        lock (_lock)
        {
            foreach (var pending in Resume(lastEventId))
                Deliver(connection, pending);
            _connections.Add(connection);
        }
        return connection;
    }

    /// <summary>Schließt alle Streams eines Users (Sperre oder neue Token-Generation, D17, verdrahtet ab T10).</summary>
    public int CloseUser(Guid userId) => Close(c => c.Subscriber.UserId == userId);

    /// <summary>Schließt alle Streams (neue Generation aller User, <c>keys/rotate</c> mit <c>revokeLogins</c>, D33).</summary>
    public int CloseAll() => Close(_ => true);

    private int Close(Func<EventConnection, bool> predicate)
    {
        lock (_lock)
        {
            var closed = _connections.Where(predicate).ToList();
            foreach (var connection in closed)
                connection.Complete();
            return closed.Count;
        }
    }

    private void Publish(IClientEvent clientEvent)
    {
        lock (_lock)
        {
            var buffered = new BufferedEvent(++_lastSequence, clientEvent);
            _buffer.Enqueue(buffered);
            while (_buffer.Count > _bufferCapacity)
                _buffer.Dequeue();
            foreach (var connection in _connections)
                Deliver(connection, new OutgoingEvent(FormatId(buffered.Sequence), clientEvent));
        }
    }

    private IEnumerable<OutgoingEvent> Resume(string? lastEventId)
    {
        if (string.IsNullOrEmpty(lastEventId))
            return [];

        var position = FormatId(_lastSequence);
        if (!TryParseId(lastEventId, out var version, out var boot, out var sequence))
            return [Resync(position, ResyncEvent.UnknownEventId)];
        if (version != VersionTag)
        {
            return
            [
                new OutgoingEvent(position, new ServerUpdatedEvent(new ServerUpdatedData(_systemInfo.Get().Version))),
                Resync(position, ResyncEvent.UnknownEventId),
            ];
        }
        if (boot != BootId || sequence > _lastSequence)
            return [Resync(position, ResyncEvent.UnknownEventId)];

        // Lückenlos nur, wenn das Event direkt nach der ID noch im Puffer liegt.
        var oldest = _buffer.Count == 0 ? _lastSequence + 1 : _buffer.Peek().Sequence;
        if (sequence + 1 < oldest)
            return [Resync(position, ResyncEvent.Overflow)];
        return _buffer.Where(e => e.Sequence > sequence).Select(e => new OutgoingEvent(FormatId(e.Sequence), e.Event)).ToList();
    }

    private static OutgoingEvent Resync(string position, string reason) => new(position, new ResyncEvent(new ResyncData(reason)));

    private void Deliver(EventConnection connection, OutgoingEvent outgoing)
    {
        if (connection.IsCompleted || !_visibility.CanSee(connection.Subscriber, outgoing.Event))
            return;
        if (!connection.TryWrite(outgoing))
        {
            LogConnectionOverflow(_logger, connection.Subscriber.UserId);
            connection.Complete();
        }
    }

    internal void Remove(EventConnection connection)
    {
        lock (_lock)
            _connections.Remove(connection);
    }

    private string FormatId(long sequence) => string.Create(CultureInfo.InvariantCulture, $"{VersionTag}-{BootId}-{sequence}");

    private static bool TryParseId(string id, out string version, out string boot, out long sequence)
    {
        var parts = id.Split('-');
        version = parts.Length == 3 ? parts[0] : string.Empty;
        boot = parts.Length == 3 ? parts[1] : string.Empty;
        sequence = 0;
        return parts.Length == 3 && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out sequence);
    }

    private static string BuildVersion() =>
        typeof(EventHub).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public void Dispose()
    {
        _subscription.Dispose();
        lock (_lock)
        {
            foreach (var connection in _connections)
                connection.Complete();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event stream of user {UserId} fell too far behind and was closed")]
    private static partial void LogConnectionOverflow(ILogger logger, Guid userId);

    private sealed record BufferedEvent(long Sequence, IClientEvent Event);
}

/// <summary>Ein Event mit seiner SSE-ID, bereit zum Schreiben.</summary>
public sealed record OutgoingEvent(string Id, IClientEvent Event);

/// <summary>Ein offener Event-Stream. Endet der Reader, schließt der Endpunkt die Antwort.</summary>
public sealed class EventConnection : IDisposable
{
    private readonly EventHub _hub;
    private readonly Channel<OutgoingEvent> _channel;

    internal EventConnection(EventHub hub, EventSubscriber subscriber, int capacity)
    {
        _hub = hub;
        Subscriber = subscriber;
        _channel = Channel.CreateBounded<OutgoingEvent>(new BoundedChannelOptions(capacity) { SingleReader = true });
    }

    public EventSubscriber Subscriber { get; }

    public ChannelReader<OutgoingEvent> Reader => _channel.Reader;

    internal bool IsCompleted { get; private set; }

    internal bool TryWrite(OutgoingEvent outgoing) => _channel.Writer.TryWrite(outgoing);

    internal void Complete()
    {
        IsCompleted = true;
        _channel.Writer.TryComplete();
    }

    public void Dispose()
    {
        Complete();
        _hub.Remove(this);
    }
}
