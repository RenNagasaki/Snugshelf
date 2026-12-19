using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Import.Sources;

/// <summary>Ergebnis einer Prüfung des <c>SourceInstanceKey</c> (D46).</summary>
public enum SourceInstanceCheck
{
    /// <summary>Gleicher Schlüssel oder neue Quelle ohne Konflikt.</summary>
    Ok,

    /// <summary>Mit <c>acceptNewInstance=true</c>: der neue Schlüssel ersetzt den alten (im Kontext, nicht gespeichert).</summary>
    Replaced,

    /// <summary>Anderer Schlüssel ohne Bestätigung: Lauf <c>Failed</c> mit Admin-Hinweis, <c>PUT</c>/<c>reactivate</c> 409 <c>import.source_instance_mismatch</c>.</summary>
    Mismatch,

    /// <summary>Den Schlüssel trägt eine andere aktive Quelle: 409 <c>import.source_exists</c>.</summary>
    Exists,

    /// <summary>Den Schlüssel trägt eine archivierte Quelle: 409 <c>import.source_archived</c>, die UI bietet Reaktivieren an.</summary>
    Archived,
}

/// <summary>
/// Prüfung des <c>SourceInstanceKey</c> (D46, Review Restplan H-6): einmal umgesetzt, gerufen bei Anlegen, Test, Lauf,
/// <c>PUT</c> und Reaktivieren (<c>m35-sources</c>, <c>m35-merge</c>). Liest nur, ändert höchstens den Schlüssel der
/// Quelle im Kontext des Aufrufers.
/// </summary>
public interface ISourceInstanceGuard
{
    /// <summary>Vor <c>POST /import/sources</c>: gibt es die Instanz schon (aktiv oder archiviert)?</summary>
    Task<SourceInstanceCheck> CheckNewAsync(SnugshelfDbContext db, string type, string reportedKey, CancellationToken cancellationToken);

    /// <summary>Für eine vorhandene Quelle: Vergleich mit dem gemeldeten Schlüssel, bei <paramref name="acceptNewInstance"/> Ersetzen.</summary>
    Task<SourceInstanceCheck> CheckExistingAsync(SnugshelfDbContext db, ImportSource source, string reportedKey, bool acceptNewInstance, CancellationToken cancellationToken);
}

public sealed class SourceInstanceGuard : ISourceInstanceGuard
{
    public async Task<SourceInstanceCheck> CheckNewAsync(SnugshelfDbContext db, string type, string reportedKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(reportedKey);
        return await HolderAsync(db, type, reportedKey, exceptId: null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SourceInstanceCheck> CheckExistingAsync(
        SnugshelfDbContext db, ImportSource source, string reportedKey, bool acceptNewInstance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(reportedKey);
        if (string.Equals(source.SourceInstanceKey, reportedKey, StringComparison.Ordinal))
            return SourceInstanceCheck.Ok;
        if (!acceptNewInstance)
            return SourceInstanceCheck.Mismatch;
        // Trägt ihn schon eine andere Quelle, ginge der Unique-Index (Type, SourceInstanceKey) verloren: 409 source_exists,
        // auch wenn die andere archiviert ist (D46).
        if (await HolderAsync(db, source.Type, reportedKey, source.Id, cancellationToken).ConfigureAwait(false) != SourceInstanceCheck.Ok)
            return SourceInstanceCheck.Exists;
        source.SourceInstanceKey = reportedKey;
        return SourceInstanceCheck.Replaced;
    }

    private static async Task<SourceInstanceCheck> HolderAsync(SnugshelfDbContext db, string type, string key, Guid? exceptId, CancellationToken cancellationToken)
    {
        var holder = await db.ImportSources.AsNoTracking()
            .Where(s => s.Type == type && s.SourceInstanceKey == key && (exceptId == null || s.Id != exceptId))
            .Select(s => new { s.ArchivedAt }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (holder is null)
            return SourceInstanceCheck.Ok;
        return holder.ArchivedAt is null ? SourceInstanceCheck.Exists : SourceInstanceCheck.Archived;
    }
}
