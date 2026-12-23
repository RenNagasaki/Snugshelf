using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Http;
using Entity = Snugshelf.Core.Entities.ServerSettings;

namespace Snugshelf.Server.Settings;

/// <summary>
/// Serverweite Einstellungen aus der DB (D120, D125). <see cref="FeaturedLibraryIds"/> leer = alle Bibliotheken, gelöschte
/// Bibliotheken fallen beim Lesen heraus. <see cref="LiveTvCreators"/> (<c>admins</c>, <c>adminsAndAllowed</c>) and
/// <see cref="LiveTvDefaultPlayback"/> (<c>clientStitching</c>, <c>liveHls</c>) are camelCase texts like the other enum texts.
/// <see cref="AmbientBackdropEnabled"/> (D151) is only effective with <see cref="BackdropEnabled"/>. <see cref="AdminContact"/>
/// (VIEWS.md 8.2) is the contact line signed-in users read through <c>GET /server/contact</c>, <c>null</c> = none.
/// </summary>
public sealed record ServerSettingsView(
    string MetadataLanguage,
    DateTimeOffset? UpdatedAt,
    bool BackdropEnabled,
    bool ThemeMusicEnabled,
    int ThemeVolume,
    bool ThemeDownload,
    IReadOnlyList<Guid> FeaturedLibraryIds,
    string LiveTvCreators,
    string LiveTvDefaultPlayback,
    bool TrailerEmbedEnabled,
    bool AmbientBackdropEnabled,
    string? AdminContact);

/// <summary>
/// Ersetzt die Einstellungen. <c>metadataLanguage</c> ist ein Tag wie <c>de</c> oder <c>de-DE</c>. Die Felder aus D125 dürfen
/// fehlen (<c>null</c>), dann bleibt der gespeicherte Wert. <c>adminContact</c> is trimmed, an empty text removes it.
/// </summary>
public sealed record ServerSettingsUpdate(
    string MetadataLanguage,
    bool? BackdropEnabled = null,
    bool? ThemeMusicEnabled = null,
    int? ThemeVolume = null,
    bool? ThemeDownload = null,
    IReadOnlyList<Guid>? FeaturedLibraryIds = null,
    string? LiveTvCreators = null,
    string? LiveTvDefaultPlayback = null,
    bool? TrailerEmbedEnabled = null,
    bool? AmbientBackdropEnabled = null,
    string? AdminContact = null);

/// <summary>
/// What every signed-in client needs for detail pages (D125, <c>GET /playback/presentation</c>) and for the app-wide
/// backdrop (D151).
/// </summary>
public sealed record PresentationSettings(bool BackdropEnabled, bool ThemeMusicEnabled, int ThemeVolume, bool TrailerEmbedEnabled = true,
    bool AmbientBackdropEnabled = true);

/// <summary>The admin contact every signed-in user may read (VIEWS.md 8.2, <c>GET /server/contact</c>), <c>null</c> = none set.</summary>
public sealed record ServerContactView(string? Contact);

public sealed class ServerSettingsService(IDbContextFactory<SnugshelfDbContext> contexts, ServerSettingsSnapshot snapshot, TimeProvider time)
{
    public const int MaxFeaturedLibraries = 100;

    public async Task<ServerSettingsView> GetAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.ServerSettings.AsNoTracking().SingleAsync(s => s.Id == Entity.SingletonId, cancellationToken).ConfigureAwait(false);
        return await ViewAsync(db, row, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ServerContactView> ContactAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ServerSettings.AsNoTracking().Where(s => s.Id == Entity.SingletonId)
            .Select(s => new ServerContactView(s.AdminContact)).SingleAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<PresentationSettings> PresentationAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ServerSettings.AsNoTracking().Where(s => s.Id == Entity.SingletonId)
            .Select(s => new PresentationSettings(s.BackdropEnabled, s.ThemeMusicEnabled, s.ThemeVolume, s.TrailerEmbedEnabled, s.AmbientBackdropEnabled)).SingleAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ungültiger Wert → Ablehnung (400 <c>request.invalid</c> mit Text), sonst gespeichert. Ein Sprachwechsel stößt keinen Refresh an (die WebUI weist auf
    /// „Metadaten aktualisieren“ hin). Gleichzeitiges Ersetzen: der letzte gewinnt.
    /// </summary>
    public async Task<(ServerSettingsView? View, SettingsError? Error)> ReplaceAsync(ServerSettingsUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (!MetadataLanguages.IsValid(update.MetadataLanguage))
            return (null, Refused($"metadataLanguage '{update.MetadataLanguage}' is not a language tag like de or de-DE.",
                ProblemText.Of("problems.request.invalid.server_settings_metadata_language", ("value", update.MetadataLanguage))));
        if (update.ThemeVolume is < 0 or > Entity.MaxThemeVolume)
            return (null, Refused($"themeVolume is 0 to {Entity.MaxThemeVolume}.",
                ProblemText.Of("problems.request.invalid.server_settings_theme_volume", ("max", Entity.MaxThemeVolume))));
        var featured = update.FeaturedLibraryIds?.Distinct().ToList();
        if (featured is { Count: > MaxFeaturedLibraries })
            return (null, Refused($"featuredLibraryIds has at most {MaxFeaturedLibraries} entries.",
                ProblemText.Of("problems.request.invalid.server_settings_featured_count", ("max", MaxFeaturedLibraries))));
        LiveTvCreators? creators = null;
        if (update.LiveTvCreators is not null && (creators = Parse<LiveTvCreators>(update.LiveTvCreators)) is null)
            return (null, Refused($"liveTvCreators must be {Names<LiveTvCreators>()}.",
                ProblemText.Of("problems.request.invalid.server_settings_live_tv_creators", ("choices", Choices<LiveTvCreators>()))));
        var contact = update.AdminContact?.Trim();
        if (contact is { Length: > Entity.MaxAdminContactLength })
            return (null, Refused($"adminContact has at most {Entity.MaxAdminContactLength} characters.",
                ProblemText.Of("problems.request.invalid.server_settings_admin_contact_length", ("max", Entity.MaxAdminContactLength))));
        LiveTvPlayback? playback = null;
        if (update.LiveTvDefaultPlayback is not null && (playback = Parse<LiveTvPlayback>(update.LiveTvDefaultPlayback)) is null)
            return (null, Refused($"liveTvDefaultPlayback must be {Names<LiveTvPlayback>()}.",
                ProblemText.Of("problems.request.invalid.server_settings_live_tv_playback", ("choices", Choices<LiveTvPlayback>()))));
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (featured is { Count: > 0 })
            {
                var known = await db.Libraries.AsNoTracking().Where(l => featured.Contains(l.Id)).Select(l => l.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                var unknown = featured.Where(id => !known.Contains(id)).ToList();
                if (unknown.Count > 0)
                    return (null, Refused($"featuredLibraryIds: library {unknown[0]} does not exist.",
                        ProblemText.Of("problems.request.invalid.server_settings_featured_unknown")));
            }
            var row = await db.ServerSettings.SingleAsync(s => s.Id == Entity.SingletonId, cancellationToken).ConfigureAwait(false);
            row.MetadataLanguage = update.MetadataLanguage;
            row.BackdropEnabled = update.BackdropEnabled ?? row.BackdropEnabled;
            row.AmbientBackdropEnabled = update.AmbientBackdropEnabled ?? row.AmbientBackdropEnabled;
            row.ThemeMusicEnabled = update.ThemeMusicEnabled ?? row.ThemeMusicEnabled;
            row.ThemeVolume = update.ThemeVolume ?? row.ThemeVolume;
            row.ThemeDownload = update.ThemeDownload ?? row.ThemeDownload;
            if (featured is not null)
                row.FeaturedLibraryIds = featured;
            row.LiveTvCreators = creators ?? row.LiveTvCreators;
            row.LiveTvDefaultPlayback = playback ?? row.LiveTvDefaultPlayback;
            row.TrailerEmbedEnabled = update.TrailerEmbedEnabled ?? row.TrailerEmbedEnabled;
            if (contact is not null)
                row.AdminContact = contact.Length == 0 ? null : contact;
            row.UpdatedAt = time.GetUtcNow();
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                snapshot.Set(row.TrailerEmbedEnabled);
                return (await ViewAsync(db, row, cancellationToken).ConfigureAwait(false), null);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
            }
        }
    }

    private static async Task<ServerSettingsView> ViewAsync(SnugshelfDbContext db, Entity row, CancellationToken cancellationToken)
    {
        var ids = row.FeaturedLibraryIds;
        var existing = ids.Count == 0
            ? []
            : await db.Libraries.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ServerSettingsView(row.MetadataLanguage, row.UpdatedAt, row.BackdropEnabled, row.ThemeMusicEnabled, row.ThemeVolume, row.ThemeDownload,
            [.. ids.Where(existing.Contains)], Name(row.LiveTvCreators), Name(row.LiveTvDefaultPlayback),
            row.TrailerEmbedEnabled, row.AmbientBackdropEnabled, row.AdminContact);
    }

    private static string Name<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static T? Parse<T>(string text) where T : struct, Enum =>
        Enum.GetValues<T>().Select(v => (T?)v).FirstOrDefault(v => Name(v!.Value) == text);

    private static string Names<T>() where T : struct, Enum => string.Join(" or ", Enum.GetValues<T>().Select(v => $"'{Name(v)}'"));

    private static string Choices<T>() where T : struct, Enum => string.Join(", ", Enum.GetValues<T>().Select(v => Name(v)));

    private static SettingsError Refused(string message, ProblemText text) => new(ProblemCodes.BadRequest, message, text);
}
