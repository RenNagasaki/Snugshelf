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
using Snugshelf.LibraryTypes.Video;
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

    /// <summary>Laufzeit der Versionen aus <see cref="AddMovieAsync"/> (Gesehen-Schwelle, M3 Welle 0d B-4).</summary>
    public static TimeSpan MovieRuntime { get; } = TimeSpan.FromMinutes(100);

    /// <summary>
    /// Film mit zwei Versionen ohne echte Dateien (Größe 1): MKV mit h264, Audio <c>deu</c>, SRT <c>eng</c> und MP4 720p,
    /// je mit <see cref="MovieRuntime"/>. Für Tests, die nur Register, Filter und Entscheidung brauchen.
    /// </summary>
    public static async Task<PlaybackMedia> AddMovieAsync(AuthHost host, AuthTokens admin, CancellationToken cancellationToken)
    {
        var (libraryId, folder) = await AddMovieLibraryAsync(host, admin, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var item = NewMovie(libraryId, now);
        var version = new MediaVersion { ItemId = item.Id, Container = "mkv", Height = 1080, Runtime = MovieRuntime };
        var file = new MediaFile { MediaVersionId = version.Id, Path = Path.Combine(folder, "a.mkv"), MTime = now, Size = 1 };
        var other = new MediaVersion { ItemId = item.Id, Container = "mp4", Height = 720, Runtime = MovieRuntime };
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
        var streams = StreamsOf(file, generated);
        db.AddRange(item, version, file);
        db.AddRange(streams);
        await db.SaveChangesAsync(cancellationToken);
        Guid? Find(MediaStreamType type) => streams.FirstOrDefault(s => s.Type == type)?.Id;
        return new PlaybackMedia(item.Id, version.Id, file.Id, Guid.Empty, Find(MediaStreamType.Audio) ?? Guid.Empty,
            Find(MediaStreamType.Subtitle) ?? Guid.Empty, generated.Path);
    }

    /// <summary>
    /// Ein Film aus mehreren erzeugten Teilen in einer Version (D88), <c>PartNumber</c> 1 bis n, Laufzeit als Summe wie beim
    /// Scanner. Gibt Item, Version und die Dateien samt Spuren in Teil-Reihenfolge zurück.
    /// </summary>
    public static async Task<(Guid ItemId, Guid VersionId, IReadOnlyList<MediaFile> Files)> AddGeneratedPartsAsync(AuthHost host, AuthTokens admin,
        IReadOnlyList<TestMediaSpec> parts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var (libraryId, folder) = await AddMovieLibraryAsync(host, admin, cancellationToken);
        var item = NewMovie(libraryId, DateTimeOffset.UtcNow);
        var first = parts[0];
        var version = new MediaVersion
        {
            ItemId = item.Id, Container = first.Container, Height = first.Height, Width = first.Width, VideoRange = "SDR",
            Runtime = TimeSpan.FromSeconds(parts.Sum(p => p.Seconds)),
        };
        await using var db = await host.DbAsync(cancellationToken);
        var folderId = await db.LibraryFolders.Where(f => f.LibraryId == libraryId).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(cancellationToken);
        var files = new List<MediaFile>();
        foreach (var (spec, number) in parts.Select((p, i) => (p, i + 1)))
        {
            var generated = await TestMedia.CreateAsync(folder, spec, cancellationToken);
            var info = new FileInfo(generated.Path);
            var file = new MediaFile
            {
                MediaVersionId = version.Id, Path = generated.Path, MTime = info.LastWriteTimeUtc, Size = info.Length, LibraryFolderId = folderId,
                PartNumber = number, Runtime = TimeSpan.FromSeconds(spec.Seconds),
            };
            file.Streams.AddRange(StreamsOf(file, generated));
            files.Add(file);
        }
        db.AddRange(item, version);
        db.AddRange(files);
        await db.SaveChangesAsync(cancellationToken);
        return (item.Id, version.Id, files);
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

    /// <summary>
    /// Serienbibliothek (Ordner <c>media/shows-{n}</c>, mehrere Serien je Host möglich) mit Serie, Staffeln und Folgen ohne echte
    /// Dateien (M3 Welle 0d, B-4): <paramref name="episodesPerSeason"/> je Staffel ab Staffel 1, je Folge eine Version mit
    /// <paramref name="runtime"/> (Standard 45 min), eine Datei (Größe 1), Video h264, Audio <c>eng</c> (Default) und <c>jpn</c>,
    /// SRT <c>ger</c> und <c>eng</c>. Mit <paramref name="libraryId"/> in eine vorhandene Serienbibliothek.
    /// </summary>
    public static async Task<PlaybackShow> AddShowAsync(AuthHost host, AuthTokens admin, IReadOnlyList<int> episodesPerSeason,
        CancellationToken cancellationToken, TimeSpan? runtime = null, string title = "Serie", Guid? libraryId = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(admin);
        ArgumentNullException.ThrowIfNull(episodesPerSeason);
        string folder;
        if (libraryId is { } existing)
        {
            await using var lookup = await host.DbAsync(cancellationToken);
            folder = await lookup.LibraryFolders.Where(f => f.LibraryId == existing).Select(f => f.Path).FirstAsync(cancellationToken);
        }
        else
        {
            folder = Path.Combine(host.Database.Root, "media", $"shows-{Guid.CreateVersion7():N}");
            Directory.CreateDirectory(folder);
            var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/libraries", admin.AccessToken,
                new { name = $"Shows {Path.GetFileName(folder)}", type = "shows", folders = new[] { folder } }, cancellationToken);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            libraryId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken)).RootElement.GetProperty("id").GetGuid();
        }
        var library = libraryId.Value;
        var now = DateTimeOffset.UtcNow;
        Item NewItem(ItemKind kind, string name, Guid? parent, int? index) => new()
        {
            LibraryId = library, Kind = kind, Title = name, SortTitle = name, ParentId = parent, IndexNumber = index, AddedAt = now, CreatedAt = now, UpdatedAt = now,
        };
        var show = NewItem(VideoKinds.Show, title, null, null);
        await using var db = await host.DbAsync(cancellationToken);
        db.Add(show);
        var seasons = new List<Guid>();
        var episodes = new List<PlaybackEpisode>();
        for (var s = 0; s < episodesPerSeason.Count; s++)
        {
            var season = NewItem(VideoKinds.Season, $"Staffel {s + 1}", show.Id, s + 1);
            db.Add(season);
            seasons.Add(season.Id);
            for (var e = 1; e <= episodesPerSeason[s]; e++)
            {
                var episode = NewItem(VideoKinds.Episode, $"{title} S{s + 1}E{e}", season.Id, e);
                var version = new MediaVersion { ItemId = episode.Id, Container = "mkv", Height = 720, VideoRange = "SDR", Runtime = runtime ?? TimeSpan.FromMinutes(45) };
                var file = new MediaFile { MediaVersionId = version.Id, Path = Path.Combine(folder, $"{show.Id:N}-s{s + 1}e{e}.mkv"), MTime = now, Size = 1 };
                db.AddRange(episode, version, file,
                    new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" },
                    new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "eng", IsDefault = true },
                    new MediaStream { MediaFileId = file.Id, Index = 2, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "jpn" },
                    new MediaStream { MediaFileId = file.Id, Index = 3, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "ger" },
                    new MediaStream { MediaFileId = file.Id, Index = 4, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "eng" });
                episodes.Add(new PlaybackEpisode(episode.Id, season.Id, s + 1, e, version.Id));
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        return new PlaybackShow(library, show.Id, seasons, episodes);
    }

    /// <summary>
    /// Normaler User mit eigener Anmeldung (M3 Welle 0d, B-4): Zugriff auf <paramref name="libraryIds"/> über
    /// <c>PUT /users/{id}/libraries</c>, optional Altersgrenze über <c>PATCH /users/{id}</c>.
    /// </summary>
    public static async Task<(Guid UserId, AuthTokens Tokens)> AddUserAsync(AuthHost host, AuthTokens admin, string name,
        IReadOnlyList<Guid> libraryIds, CancellationToken cancellationToken, int? maxAge = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(admin);
        var user = await host.CreateUserAsync(name, AdminPassword, UserRole.User, cancellationToken);
        using (var access = await host.SendJsonAsync(HttpMethod.Put, $"/api/v1/users/{user.Id}/libraries", admin.AccessToken, new { libraryIds }, cancellationToken))
            Assert.True(access.IsSuccessStatusCode, await access.Content.ReadAsStringAsync(cancellationToken));
        if (maxAge is { } age)
        {
            using var patch = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{user.Id}", admin.AccessToken, new { maxAge = age }, cancellationToken);
            Assert.True(patch.IsSuccessStatusCode, await patch.Content.ReadAsStringAsync(cancellationToken));
        }
        return (user.Id, await host.LoginAsync(name, AdminPassword, cancellationToken));
    }

    /// <summary>Neue Anmeldung desselben Users = ein weiteres Device (Passwort <see cref="AdminPassword"/>).</summary>
    public static Task<AuthTokens> NewDeviceAsync(AuthHost host, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.LoginAsync(name, AdminPassword, cancellationToken);
    }

    /// <summary><c>GET /sessions/{id}</c>, erwartet 200.</summary>
    public static async Task<SessionView> GetSessionAsync(AuthHost host, AuthTokens tokens, Guid sessionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(tokens);
        using var response = await host.SendAsync(HttpMethod.Get, $"/api/v1/sessions/{sessionId}", tokens.AccessToken, cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(cancellationToken));
        return (await response.Content.ReadFromJsonAsync<SessionView>(Json, cancellationToken))!;
    }

    /// <summary><c>POST /sessions/{id}/progress</c> ohne Prüfung der Antwort.</summary>
    public static Task<HttpResponseMessage> ProgressAsync(AuthHost host, AuthTokens tokens, Guid sessionId, long positionTicks, bool paused,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(tokens);
        return host.SendJsonAsync(HttpMethod.Post, $"/api/v1/sessions/{sessionId}/progress", tokens.AccessToken, new { positionTicks, paused }, cancellationToken);
    }

    /// <summary><c>POST /sessions/{id}/progress</c>, erwartet 200.</summary>
    public static async Task<SessionView> ProgressOkAsync(AuthHost host, AuthTokens tokens, Guid sessionId, long positionTicks, bool paused,
        CancellationToken cancellationToken)
    {
        using var response = await ProgressAsync(host, tokens, sessionId, positionTicks, paused, cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(cancellationToken));
        return (await response.Content.ReadFromJsonAsync<SessionView>(Json, cancellationToken))!;
    }

    /// <summary><c>DELETE /sessions/{id}</c> (Stopp, <c>EndReason=Stopped</c>), erwartet 200. Vorher einen letzten Progress senden.</summary>
    public static async Task<SessionView> StopAsync(AuthHost host, AuthTokens tokens, Guid sessionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(tokens);
        using var response = await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{sessionId}", tokens.AccessToken, cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(cancellationToken));
        return (await response.Content.ReadFromJsonAsync<SessionView>(Json, cancellationToken))!;
    }

    /// <summary>Spuren einer erzeugten Datei, so wie der Scanner sie anlegen würde.</summary>
    private static List<MediaStream> StreamsOf(MediaFile file, GeneratedMedia generated) => [.. generated.Streams.Select(s => new MediaStream
    {
        MediaFileId = file.Id, Index = s.Index, Type = s.Type, Codec = s.Codec, Language = s.Language, Channels = s.Channels,
        IsDefault = s.IsDefault, IsForced = s.IsForced, ExternalPath = s.ExternalPath, Profile = s.Profile, BitDepth = s.BitDepth,
        Width = s.Width, Height = s.Height, SampleRate = s.SampleRate,
    })];

    private static Item NewMovie(Guid libraryId, DateTimeOffset now) => new()
    {
        LibraryId = libraryId, Kind = VideoKinds.Movie, Title = "Film", SortTitle = "Film", AddedAt = now, CreatedAt = now, UpdatedAt = now,
    };
}

/// <summary>Ids einer Test-Serie aus <see cref="PlaybackHarness.AddShowAsync"/>, Folgen in Staffel-/Episodenreihenfolge.</summary>
public sealed record PlaybackShow(Guid LibraryId, Guid ShowId, IReadOnlyList<Guid> SeasonIds, IReadOnlyList<PlaybackEpisode> Episodes);

/// <summary>Eine Folge einer Test-Serie.</summary>
public sealed record PlaybackEpisode(Guid ItemId, Guid SeasonId, int Season, int Number, Guid VersionId);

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
