using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Items;

namespace Snugshelf.Streaming.Progress;

/// <summary>Ein Event der eigenen Historie (Karte baut der Host).</summary>
public sealed record PlayHistoryRow(Guid EventId, DateTimeOffset PlayedAt, PlayOrigin Origin, Guid ItemId);

/// <summary>Eine Seite: <see cref="Rows"/> neueste zuerst, <see cref="NextCursor"/> leer = letzte. <see cref="Rows"/> <c>null</c> = Cursor kaputt.</summary>
public sealed record PlayHistoryPage(IReadOnlyList<PlayHistoryRow>? Rows, string? NextCursor);

/// <summary>Lesedienst für <c>GET /users/me/history</c> (Plan <c>m3-progress</c>, Vertrag in <c>Server/Api/HistoryEndpoints</c>).</summary>
public interface IPlayHistory
{
    /// <summary>Eigene Events mit <paramref name="origins"/>, nur sichtbare Items (Join in der Abfrage), Keyset über (PlayedAt, Id) absteigend.</summary>
    Task<PlayHistoryPage> PageAsync(ItemViewer viewer, IReadOnlyCollection<PlayOrigin> origins, string? cursor, int limit, CancellationToken cancellationToken);
}

public sealed class PlayHistory(IDbContextFactory<SnugshelfDbContext> contexts) : IPlayHistory
{
    /// <summary>Standard von <c>origin</c>: „Serie gesehen“ schreibt bis zu 5.000 <c>Manual</c>-Events.</summary>
    public static IReadOnlyList<PlayOrigin> DefaultOrigins { get; } = [PlayOrigin.Session, PlayOrigin.Import];

    /// <summary>Komma-Liste aus <c>session</c>, <c>import</c>, <c>manual</c> (Groß/klein egal); leer = Standard, Unbekanntes → <c>null</c>.</summary>
    public static IReadOnlyList<PlayOrigin>? ParseOrigins(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return DefaultOrigins;
        var origins = new List<PlayOrigin>();
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            PlayOrigin? origin = part.ToUpperInvariant() switch
            {
                "SESSION" => PlayOrigin.Session,
                "IMPORT" => PlayOrigin.Import,
                "MANUAL" => PlayOrigin.Manual,
                _ => null,
            };
            if (origin is not { } known)
                return null;
            if (!origins.Contains(known))
                origins.Add(known);
        }
        return origins.Count == 0 ? DefaultOrigins : origins;
    }

    public async Task<PlayHistoryPage> PageAsync(ItemViewer viewer, IReadOnlyCollection<PlayOrigin> origins, string? cursor, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(origins);
        HistoryCursor? after = null;
        if (cursor is { Length: > 0 })
        {
            if (HistoryCursor.Decode(cursor) is not { } decoded)
                return new PlayHistoryPage(null, null);
            after = decoded;
        }
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var userId = viewer.UserId;
        var wanted = origins.ToList();
        var visible = db.VisibleItemsFor(viewer);
        var events = from e in db.PlayEvents.AsNoTracking()
                     join i in visible on e.ItemId equals (Guid?)i.Id
                     where e.UserId == userId && wanted.Contains(e.Origin)
                     select e;
        if (after is { } c)
        {
            var at = c.PlayedAt;
            var id = c.Id;
            events = events.Where(e => e.PlayedAt < at || (e.PlayedAt == at && e.Id.CompareTo(id) < 0));
        }
        var rows = await events.OrderByDescending(e => e.PlayedAt).ThenByDescending(e => e.Id)
            .Select(e => new PlayHistoryRow(e.Id, e.PlayedAt, e.Origin, e.ItemId!.Value))
            .Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        string? next = null;
        if (rows.Count > limit)
        {
            var last = rows[limit - 1];
            next = new HistoryCursor(last.PlayedAt, last.EventId).Encode();
            rows.RemoveRange(limit, rows.Count - limit);
        }
        return new PlayHistoryPage(rows, next);
    }
}

/// <summary>Undurchsichtiger Cursor der Historie: UTC-Ticks von <c>PlayedAt</c> und Id der letzten Zeile, Base64Url.</summary>
public sealed record HistoryCursor(DateTimeOffset PlayedAt, Guid Id)
{
    private const string Prefix = "h1";

    public string Encode() => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(
        string.Join(':', Prefix, PlayedAt.UtcTicks.ToString(CultureInfo.InvariantCulture), Id.ToString("N"))));

    public static HistoryCursor? Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text)).Split(':');
            if (parts.Length != 3 || parts[0] != Prefix
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTimeOffset.MaxValue.UtcTicks
                || !Guid.TryParseExact(parts[2], "N", out var id))
                return null;
            return new HistoryCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
