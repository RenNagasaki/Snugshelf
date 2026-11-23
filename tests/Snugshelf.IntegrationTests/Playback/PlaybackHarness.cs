using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Gemeinsame Helfer der Wiedergabe-Tests (M3 Welle 0b, Review 2026-11-23 B-9) für <c>PlaybackFlowTests</c> und die Pläne
/// <c>m3-sessions</c>, <c>m3-direct</c>, <c>m3-transcode</c>: Host mit echter Anmeldung (<c>decide</c> braucht das Device),
/// Bibliothek mit Film, <c>decide</c>, anonyme Medien-Requests, JSON wie die API. Echte Dateien über <see cref="TestMedia"/>,
/// feste Entscheidungen über <see cref="TestDoubles"/>.
/// </summary>
public static class PlaybackHarness
{
    public const string AdminName = "admin";

    public const string AdminPassword = "correct horse battery";

    /// <summary>JSON der API: camelCase, Enums als Text.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Host mit Admin. <paramref name="extra"/> ersetzt Dienste (z. B. <see cref="TestDoubles.UseDecision"/>).</summary>
    public static async Task<(AuthHost Host, AuthTokens Admin)> StartAsync(DatabaseKind kind, PostgresFixture postgres, CancellationToken cancellationToken,
        Action<IServiceCollection>? extra = null)
    {
        var host = await AuthHost.StartAsync(kind, postgres, cancellationToken, extra);
        await host.CreateUserAsync(AdminName, AdminPassword, UserRole.Admin, cancellationToken);
        return (host, await host.LoginAsync(AdminName, AdminPassword, cancellationToken));
    }

    /// <summary>Wie <see cref="StartAsync(DatabaseKind, PostgresFixture, CancellationToken, Action{IServiceCollection}?)"/> mit Einstellungen (z. B. <c>("Playback:ServerMaxTranscodes", "1")</c>, <c>Transcode:MaxSizeGb</c>).</summary>
    public static async Task<(AuthHost Host, AuthTokens Admin)> StartAsync(DatabaseKind kind, PostgresFixture postgres, CancellationToken cancellationToken,
        Action<IServiceCollection>? extra, params (string Key, string? Value)[] settings)
    {
        var host = await AuthHost.StartAsync(kind, postgres, cancellationToken, extra, settings);
        await host.CreateUserAsync(AdminName, AdminPassword, UserRole.Admin, cancellationToken);
        return (host, await host.LoginAsync(AdminName, AdminPassword, cancellationToken));
    }

    /// <summary>Legt eine Filmbibliothek an (Ordner unter dem Test-Root) und liefert ihre Id und den Ordner.</summary>
    public static async Task<(Guid LibraryId, string Folder)> AddMovieLibraryAsync(AuthHost host, AuthTokens admin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(admin);
        var folder = Path.Combine(host.Database.Root, "media", "movies");
        Directory.CreateDirectory(folder);
        var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/libraries", admin.AccessToken,
            new { name = "Movies", type = "movies", folders = new[] { folder } }, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var libraryId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken)).RootElement.GetProperty("id").GetGuid();
        return (libraryId, folder);
    }

    /// <summary>
    /// Film mit zwei Versionen ohne echte Dateien (Größe 1): MKV mit h264, Audio <c>deu</c>, SRT <c>eng</c> und MP4 720p.
    /// Für Tests, die nur Register, Filter und Entscheidung brauchen.
    /// </summary>
    public static async Task<PlaybackMedia> AddMovieAsync(AuthHost host, AuthTokens admin, CancellationToken cancellationToken)
    {
        var (libraryId, folder) = await AddMovieLibraryAsync(host, admin, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var item = NewMovie(libraryId, now);
        var version = new MediaVersion { ItemId = item.Id, Container = "mkv", Height = 1080 };
        var file = new MediaFile { MediaVersionId = version.Id, Path = Path.Combine(folder, "a.mkv"), MTime = now, Size = 1 };
        var other = new MediaVersion { ItemId = item.Id, Container = "mp4", Height = 720 };
        var otherFile = new MediaFile { MediaVersionId = other.Id, Path = Path.Combine(folder, "b.mp4"), MTime = now, Size = 1 };
        var audio = new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Language = "deu" };
        var subtitle = new MediaStream { MediaFileId = file.Id, Index = 2, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "eng" };
        await using var db = await host.DbAsync(cancellationToken);
        db.AddRange(item, version, file, other, otherFile, audio, subtitle,
            new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" });
        await db.SaveChangesAsync(cancellationToken);
        return new PlaybackMedia(item.Id, version.Id, file.Id, otherFile.Id, audio.Id, subtitle.Id);
    }

    /// <summary>
    /// Film mit einer echten, per <see cref="TestMedia"/> erzeugten Datei im Bibliotheksordner und ihren Spuren wie vom
    /// Scanner. Ohne ffmpeg im Pfad überspringt der Test (<c>Assert.Skip</c>).
    /// </summary>
    public static async Task<PlaybackMedia> AddGeneratedMovieAsync(AuthHost host, AuthTokens admin, TestMediaSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var (libraryId, folder) = await AddMovieLibraryAsync(host, admin, cancellationToken);
        var generated = await TestMedia.CreateAsync(folder, spec, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var item = NewMovie(libraryId, now);
        var version = new MediaVersion
        {
            ItemId = item.Id, Container = spec.Container, Height = spec.Height, Width = spec.Width, VideoRange = "SDR",
            Runtime = TimeSpan.FromSeconds(spec.Seconds),
        };
        var info = new FileInfo(generated.Path);
        await using var db = await host.DbAsync(cancellationToken);
        // Ordner der Datei wie beim Scanner: /files und /subtitles prüfen den Pfad gegen die Ordner der Bibliothek (m3-direct).
        var folderId = await db.LibraryFolders.Where(f => f.LibraryId == libraryId).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(cancellationToken);
        var file = new MediaFile
        {
            MediaVersionId = version.Id, Path = generated.Path, MTime = info.LastWriteTimeUtc, Size = info.Length, LibraryFolderId = folderId,
        };
        var streams = generated.Streams.Select(s => new MediaStream
        {
            MediaFileId = file.Id, Index = s.Index, Type = s.Type, Codec = s.Codec, Language = s.Language, Channels = s.Channels,
            IsDefault = s.IsDefault, IsForced = s.IsForced, ExternalPath = s.ExternalPath, Profile = s.Profile, BitDepth = s.BitDepth,
        }).ToList();
        db.AddRange(item, version, file);
        db.AddRange(streams);
        await db.SaveChangesAsync(cancellationToken);
        Guid? Find(MediaStreamType type) => streams.FirstOrDefault(s => s.Type == type)?.Id;
        return new PlaybackMedia(item.Id, version.Id, file.Id, Guid.Empty, Find(MediaStreamType.Audio) ?? Guid.Empty,
            Find(MediaStreamType.Subtitle) ?? Guid.Empty, generated.Path);
    }

    /// <summary><c>POST /playback/decide</c>, erwartet 200. Ohne <paramref name="profile"/> <see cref="Profiles.Mkv"/>.</summary>
    public static async Task<DecideResponse> DecideAsync(AuthHost host, AuthTokens tokens, Guid itemId, CancellationToken cancellationToken,
        Guid? sessionId = null, object? profile = null)
    {
        var response = await SendDecideAsync(host, tokens, new { itemId, sessionId, deviceProfile = profile ?? Profiles.Mkv }, cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(cancellationToken));
        return (await response.Content.ReadFromJsonAsync<DecideResponse>(Json, cancellationToken))!;
    }

    /// <summary><c>POST /playback/decide</c> mit beliebigem Body, für Fehlerfälle.</summary>
    public static Task<HttpResponseMessage> SendDecideAsync(AuthHost host, AuthTokens tokens, object body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(tokens);
        return host.SendJsonAsync(HttpMethod.Post, "/api/v1/playback/decide", tokens.AccessToken, body, cancellationToken);
    }

    /// <summary>Medien-URL aus <c>decide</c> ohne Anmeldung (nur <c>st</c>), relativ zur Basis.</summary>
    public static Task<HttpResponseMessage> GetAnonymousAsync(AuthHost host, string relative, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.Client.GetAsync("/" + relative, cancellationToken);
    }

    /// <summary>Das Token <c>st</c> aus einer <c>/files</c>- oder <c>/subtitles</c>-URL.</summary>
    public static string TokenOf(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Uri.UnescapeDataString(url[(url.IndexOf("st=", StringComparison.Ordinal) + 3)..]);
    }

    private static Item NewMovie(Guid libraryId, DateTimeOffset now) => new()
    {
        LibraryId = libraryId, Kind = ItemKind.Movie, Title = "Film", SortTitle = "Film", AddedAt = now, CreatedAt = now, UpdatedAt = now,
    };
}

/// <summary>Ids eines Test-Films. <see cref="Path"/> nur bei erzeugten Dateien.</summary>
public sealed record PlaybackMedia(Guid ItemId, Guid VersionId, Guid FileId, Guid OtherFileId, Guid AudioId, Guid SubtitleId, string? Path = null);

/// <summary>Geräteprofile für <c>decide</c> (anonyme Objekte wie der Client sie schickt).</summary>
public static class Profiles
{
    /// <summary>Kann MKV und MP4 mit h264/aac, ohne Untertitel-Angabe (Durchstich: Direct Play).</summary>
    public static object Mkv { get; } = new { containers = new[] { "mkv", "mp4" }, video = new[] { new { codec = "h264" } }, audio = new[] { new { codec = "aac" } } };

    /// <summary>Typischer Browser: MP4 und HLS-fMP4 mit h264/aac, WebVTT, keine Bild-Untertitel.</summary>
    public static object Browser { get; } = new
    {
        containers = new[] { "mp4", "hls-fmp4" },
        video = new[] { new { codec = "h264" } },
        audio = new[] { new { codec = "aac" } },
        subtitles = new { text = new[] { "webvtt" }, image = false },
    };
}
