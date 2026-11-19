using System.Text;

namespace Snugshelf.Server.Tests;

/// <summary>Ein gelesenes SSE-Element: Event mit ID, Typ und Daten oder ein Kommentar (Heartbeat).</summary>
public sealed record SseItem(string? Id, string? Event, string? Data, string? Comment)
{
    public bool IsHeartbeat => Comment == "heartbeat";
}

/// <summary>Liest einen Event-Stream zeilenweise nach dem SSE-Format (Leerzeile beendet ein Element).</summary>
public sealed class SseReader(Stream stream) : IDisposable
{
    private readonly StreamReader _reader = new(stream, Encoding.UTF8);

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public async Task<SseItem> ReadAsync(CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? DefaultTimeout);
        string? id = null, type = null, comment = null;
        StringBuilder? data = null;
        while (true)
        {
            var line = await _reader.ReadLineAsync(cts.Token) ?? throw new EndOfStreamException("event stream closed");
            if (line.Length == 0)
            {
                if (id is null && type is null && data is null && comment is null)
                    continue;
                return new SseItem(id, type, data?.ToString(), comment);
            }
            if (line.StartsWith(':'))
                comment = line[1..].Trim();
            else if (line.StartsWith("id: ", StringComparison.Ordinal))
                id = line[4..];
            else if (line.StartsWith("event: ", StringComparison.Ordinal))
                type = line[7..];
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
                (data ??= new StringBuilder()).Append(line[6..]);
        }
    }

    /// <summary>Nächstes Event (Kommentare übersprungen).</summary>
    public async Task<SseItem> ReadEventAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var item = await ReadAsync(cancellationToken);
            if (item.Event is not null)
                return item;
        }
    }

    /// <summary>Alle Events bis zum <paramref name="heartbeats"/>-ten Heartbeat.</summary>
    public async Task<List<SseItem>> ReadEventsUntilHeartbeatsAsync(int heartbeats, CancellationToken cancellationToken)
    {
        var events = new List<SseItem>();
        var seen = 0;
        while (seen < heartbeats)
        {
            var item = await ReadAsync(cancellationToken);
            if (item.IsHeartbeat)
                seen++;
            else if (item.Event is not null)
                events.Add(item);
        }
        return events;
    }

    public void Dispose() => _reader.Dispose();
}
