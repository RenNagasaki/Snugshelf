using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Data;

namespace Snugshelf.Import.Sources;

/// <summary>
/// Verbindung einer Quelle (M3.5 Welle 0, einmal für Quellen-Dienst, Lauf und <c>IHistorySync</c>): URL und Token mit
/// Data Protection in <c>ImportSource.ConfigEncrypted</c> (ARCHITECTURE §9 „Schlüssel“). <c>Import:Plex:Token</c>
/// (meist über <c>Import:Plex:Token_FILE</c>) gilt nur, solange genau eine nicht archivierte Plex-Quelle existiert
/// (ARCHITECTURE §9), dann ersetzt er ein gespeichertes Token. Der Admin-Hinweis bei mehreren Plex-Quellen gehört zu
/// <c>m35-sources</c>.
/// </summary>
public sealed class ImportSourceConnections(IDataProtectionProvider dataProtection, SnugshelfSettings settings)
{
    /// <summary>Zweck des Protectors. Ändern macht alle gespeicherten Verbindungen unlesbar.</summary>
    public const string Purpose = "Snugshelf.Import.ImportSource.Config";

    public const string PlexType = "plex";

    private readonly IDataProtector _protector = dataProtection.CreateProtector(Purpose);

    private sealed record Stored(string Url, string? Token);

    public string Protect(SourceConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return _protector.Protect(JsonSerializer.Serialize(new Stored(connection.Url.ToString(), connection.Token)));
    }

    /// <summary>
    /// Verbindung zum Lesen, <c>null</c> bei archivierter Quelle, ohne gespeicherte Verbindung oder wenn der Key-Ring sie
    /// nicht mehr lesen kann (der Aufrufer meldet dann <c>import.source_unreachable</c>).
    /// </summary>
    public async Task<SourceConnection?> ResolveAsync(SnugshelfDbContext db, ImportSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(source);
        if (source.ArchivedAt is not null || ReadStored(source) is not { } stored)
            return null;
        return await EffectiveAsync(db, source, stored, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Die gespeicherte Verbindung ohne die Token-Datei (zum Weiterverwenden beim <c>PUT</c>, sonst landete deren Token in der
    /// DB), <c>null</c> ohne Verbindung oder wenn der Key-Ring sie nicht mehr lesen kann. Prüft nicht, ob die Quelle archiviert ist.
    /// </summary>
    public SourceConnection? ReadStored(ImportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.ConfigEncrypted is null)
            return null;
        Stored? stored;
        try
        {
            stored = JsonSerializer.Deserialize<Stored>(_protector.Unprotect(source.ConfigEncrypted));
        }
        catch (CryptographicException)
        {
            return null;
        }
        return stored is not null && Uri.TryCreate(stored.Url, UriKind.Absolute, out var url) ? new SourceConnection(url, stored.Token) : null;
    }

    /// <summary>
    /// Wirksame Verbindung für eine neue oder gespeicherte <paramref name="connection"/> der Quelle: das Token der Einstellung,
    /// wenn es für sie gilt (wie <see cref="UsesTokenFileAsync"/>, aber ohne Blick auf <c>ArchivedAt</c>: Test beim Anlegen,
    /// <c>PUT</c> und Reaktivieren).
    /// </summary>
    public async Task<SourceConnection> EffectiveAsync(SnugshelfDbContext db, ImportSource source, SourceConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(connection);
        return await TokenFileAppliesAsync(db, source, cancellationToken).ConfigureAwait(false)
            ? connection with { Token = settings.Import.Plex.Token }
            : connection;
    }

    /// <summary>Gilt das Token aus der Einstellung für diese Quelle (Plex, gesetzt, einzige nicht archivierte Plex-Quelle)?</summary>
    public async Task<bool> UsesTokenFileAsync(SnugshelfDbContext db, ImportSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(source);
        return source.ArchivedAt is null && await TokenFileAppliesAsync(db, source, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> TokenFileAppliesAsync(SnugshelfDbContext db, ImportSource source, CancellationToken cancellationToken)
    {
        if (source.Type != PlexType || string.IsNullOrEmpty(settings.Import.Plex.Token))
            return false;
        return !await db.ImportSources.AsNoTracking()
            .AnyAsync(s => s.Type == PlexType && s.ArchivedAt == null && s.Id != source.Id, cancellationToken).ConfigureAwait(false);
    }
}
