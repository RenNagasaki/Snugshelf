using System.Net;
using SkiaSharp;

namespace Snugshelf.Metadata.Tests;

internal static class TestImages
{
    /// <summary>Ein PNG mit Farbverlauf in der verlangten Größe.</summary>
    public static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                bitmap.SetPixel(x, y, new SKColor((byte)(x * 255 / width), (byte)(y * 255 / height), 128));
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

/// <summary>Antwortet je Pfad (ohne Query) mit festem Status und Inhalt, zählt Aufrufe.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Queue<(HttpStatusCode Status, string Body)>> _routes = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public StubHandler On(string path, string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        if (!_routes.TryGetValue(path, out var queue))
            _routes[path] = queue = new Queue<(HttpStatusCode, string)>();
        queue.Enqueue((status, body));
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var path = request.RequestUri!.AbsolutePath;
        if (!_routes.TryGetValue(path, out var queue) || queue.Count == 0)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        // Der letzte Eintrag bleibt stehen und gilt für alle weiteren Aufrufe.
        var (status, body) = queue.Count > 1 ? queue.Dequeue() : queue.Peek();
        return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }
}

/// <summary>Timer feuern sofort: Backoff-Wartezeiten kosten im Test keine Zeit.</summary>
internal sealed class ImmediateTimeProvider : TimeProvider
{
    public List<TimeSpan> Delays { get; } = [];

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime > TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan)
            Delays.Add(dueTime);
        return base.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
    }
}
