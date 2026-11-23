using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.IntegrationTests.Playback.Direct;

/// <summary>
/// Plan <c>m3-direct</c> gegen den echten Host (beide Provider): <c>decide</c> → <c>/files</c> mit Range (Anfang, Mitte,
/// Ende, 416, <c>If-Range</c>), fremde Datei 403, Pfad außerhalb der Bibliotheksordner 404, <c>/subtitles</c> als WebVTT
/// aus eingebetteter und externer SRT, Spur einer anderen Version 403, <c>ExternalPath</c> außerhalb 404, zwei gleichzeitige
/// Abrufe ein Prozess, Spurwahl einer Episode → <c>UserShowPrefs</c>, die nächste Folge nimmt sie, und eine Datei über 1 GB
/// (sparse) ohne Speicherwachstum.
/// </summary>
public sealed class DirectPlayTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Files_answer_range_requests_and_only_for_the_session_version(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Container: "mp4"), Ct);
        var bytes = await File.ReadAllBytesAsync(media.Path!, Ct);

        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct, profile: Profiles.Browser);

        Assert.Equal(PlaybackMode.DirectPlay, decided.Mode);
        Assert.Empty(decided.Reasons);
        var full = await GetAsync(host, decided.StreamUrl);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal("video/mp4", full.Content.Headers.ContentType?.MediaType);
        Assert.Equal("bytes", Assert.Single(full.Headers.AcceptRanges));
        Assert.Equal(bytes, await full.Content.ReadAsByteArrayAsync(Ct));
        var etag = full.Headers.ETag!;

        var first = await GetAsync(host, decided.StreamUrl, r => r.Headers.Range = new RangeHeaderValue(0, 99));
        Assert.Equal(HttpStatusCode.PartialContent, first.StatusCode);
        Assert.Equal(bytes[..100], await first.Content.ReadAsByteArrayAsync(Ct));
        var middle = bytes.Length / 2;
        var mid = await GetAsync(host, decided.StreamUrl, r => r.Headers.Range = new RangeHeaderValue(middle, middle + 1023));
        Assert.Equal(HttpStatusCode.PartialContent, mid.StatusCode);
        Assert.Equal(bytes[middle..(middle + 1024)], await mid.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(bytes.Length, mid.Content.Headers.ContentRange?.Length);
        var end = await GetAsync(host, decided.StreamUrl, r => r.Headers.Range = new RangeHeaderValue(null, 100));
        Assert.Equal(HttpStatusCode.PartialContent, end.StatusCode);
        Assert.Equal(bytes[^100..], await end.Content.ReadAsByteArrayAsync(Ct));
        var outside = await GetAsync(host, decided.StreamUrl, r => r.Headers.Range = new RangeHeaderValue(bytes.Length + 10, null));
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, outside.StatusCode);
        Assert.Equal(bytes.Length, outside.Content.Headers.ContentRange?.Length);

        // If-Range: gleiches ETag → Teil, anderes → ganze Datei.
        var same = await GetAsync(host, decided.StreamUrl, r =>
        {
            r.Headers.Range = new RangeHeaderValue(0, 9);
            r.Headers.IfRange = new RangeConditionHeaderValue(etag);
        });
        Assert.Equal(HttpStatusCode.PartialContent, same.StatusCode);
        var other = await GetAsync(host, decided.StreamUrl, r =>
        {
            r.Headers.Range = new RangeHeaderValue(0, 9);
            r.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue("\"other\""));
        });
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);

        // Datei einer anderen Version desselben Items: 403. Datei der Version außerhalb der Bibliotheksordner: 404.
        var token = PlaybackHarness.TokenOf(decided.StreamUrl);
        var outsidePath = Path.Combine(host.Database.Root, "outside", "secret.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(outsidePath)!);
        await File.WriteAllTextAsync(outsidePath, "secret", Ct);
        Guid foreignFile;
        Guid outsideFile;
        await using (var db = await host.DbAsync(Ct))
        {
            var folderId = (await db.MediaFiles.SingleAsync(f => f.Id == media.FileId, Ct)).LibraryFolderId;
            var version = new MediaVersion { ItemId = media.ItemId, Container = "mp4" };
            var foreign = new MediaFile { MediaVersionId = version.Id, Path = media.Path + ".other.mp4", MTime = DateTimeOffset.UtcNow, Size = 1, LibraryFolderId = folderId };
            var escaped = new MediaFile { MediaVersionId = media.VersionId, Path = outsidePath, MTime = DateTimeOffset.UtcNow, Size = 6, LibraryFolderId = folderId };
            db.AddRange(version, foreign, escaped);
            await db.SaveChangesAsync(Ct);
            (foreignFile, outsideFile) = (foreign.Id, escaped.Id);
        }
        var denied = await GetAsync(host, MediaPaths.File(foreignFile, token));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(PlaybackErrors.NotInSession, await AuthHost.CodeAsync(denied, Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(host, MediaPaths.File(outsideFile, token))).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Subtitles_convert_embedded_and_external_srt_to_webvtt(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin,
            new TestMediaSpec(EmbeddedSubtitleLanguage: "ger", ExternalSubtitleLanguage: "eng"), Ct);
        var cache = host.Service<SubtitleCache>();

        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);

        Assert.Equal(PlaybackMode.DirectPlay, decided.Mode);
        Assert.Equal(["de", "en"], decided.Subtitles.Select(s => s.Language));
        var before = cache.Conversions;
        // Zwei gleichzeitige Abrufe derselben (eingebetteten) Spur: ein Prozess.
        var embedded = decided.Subtitles[0].Url;
        var both = await Task.WhenAll(GetAsync(host, embedded), GetAsync(host, embedded));
        Assert.Equal(before + 1, cache.Conversions);
        foreach (var response in both)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/vtt", response.Content.Headers.ContentType?.MediaType);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.StartsWith("WEBVTT", text, StringComparison.Ordinal);
            Assert.Contains("Line 1", text, StringComparison.Ordinal);
        }
        var external = await GetAsync(host, decided.Subtitles[1].Url);
        Assert.Equal(HttpStatusCode.OK, external.StatusCode);
        Assert.StartsWith("WEBVTT", await external.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(before + 2, cache.Conversions);

        // Spur einer anderen Version: 403. ExternalPath außerhalb der Bibliotheksordner: 404. Bild-Untertitel: 404.
        var token = PlaybackHarness.TokenOf(decided.StreamUrl);
        var outsidePath = Path.Combine(host.Database.Root, "outside", "secret.srt");
        Directory.CreateDirectory(Path.GetDirectoryName(outsidePath)!);
        await TestMedia.WriteSrtAsync(outsidePath, 2, Ct);
        Guid foreignStream;
        Guid outsideStream;
        Guid imageStream;
        await using (var db = await host.DbAsync(Ct))
        {
            var folderId = (await db.MediaFiles.SingleAsync(f => f.Id == media.FileId, Ct)).LibraryFolderId;
            var version = new MediaVersion { ItemId = media.ItemId, Container = "mkv" };
            var file = new MediaFile { MediaVersionId = version.Id, Path = media.Path + ".other.mkv", MTime = DateTimeOffset.UtcNow, Size = 1, LibraryFolderId = folderId };
            var foreign = new MediaStream { MediaFileId = file.Id, Index = 1001, Type = MediaStreamType.Subtitle, Codec = "subrip", ExternalPath = media.Path + ".fre.srt" };
            var escaped = new MediaStream { MediaFileId = media.FileId, Index = 1002, Type = MediaStreamType.Subtitle, Codec = "subrip", ExternalPath = outsidePath };
            var image = new MediaStream { MediaFileId = media.FileId, Index = 1003, Type = MediaStreamType.Subtitle, Codec = "hdmv_pgs_subtitle", ExternalPath = media.Path + ".sup" };
            db.AddRange(version, file, foreign, escaped, image);
            await db.SaveChangesAsync(Ct);
            (foreignStream, outsideStream, imageStream) = (foreign.Id, escaped.Id, image.Id);
        }
        var denied = await GetAsync(host, MediaPaths.Subtitle(foreignStream, token));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(PlaybackErrors.NotInSession, await AuthHost.CodeAsync(denied, Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(host, MediaPaths.Subtitle(outsideStream, token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(host, MediaPaths.Subtitle(imageStream, token))).StatusCode);
        Assert.Equal(before + 2, cache.Conversions);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_explicit_track_choice_of_an_episode_is_remembered_for_the_next_episode(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var show = await AddShowAsync(host, admin);
        var registry = host.Service<ISessionRegistry>();

        // Ohne Präferenz: Default-Spur (eng), Untertitel aus.
        var plain = await DecideEpisodeAsync(host, admin, show.Episodes[0].ItemId, null, null, false);
        Assert.Equal(show.Episodes[0].English, registry.Find(plain.SessionId)!.Decision.AudioStreamId);

        // Ausdrücklich jpn mit deutschen Untertiteln → an der Serie gemerkt, die nächste Folge nimmt beides.
        await DecideEpisodeAsync(host, admin, show.Episodes[0].ItemId, show.Episodes[0].Japanese, show.Episodes[0].German, false);
        await using (var db = await host.DbAsync(Ct))
        {
            var prefs = await db.UserShowPrefs.SingleAsync(p => p.UserId == admin.UserId && p.ShowId == show.ShowId, Ct);
            Assert.Equal("jpn", prefs.AudioLang);
            Assert.Equal(SubtitleMode.Always, prefs.SubtitleMode);
            Assert.Equal("ger", prefs.SubtitleLang);
        }
        var next = await DecideEpisodeAsync(host, admin, show.Episodes[1].ItemId, null, null, false, uiLanguage: "de");
        var decision = registry.Find(next.SessionId)!.Decision;
        Assert.Equal(show.Episodes[1].Japanese, decision.AudioStreamId);
        Assert.Equal(show.Episodes[1].German, decision.SubtitleStreamId);

        // subtitleOff → Off an der Serie, die nächste Folge ohne Untertitel.
        await DecideEpisodeAsync(host, admin, show.Episodes[1].ItemId, null, null, true);
        var off = await DecideEpisodeAsync(host, admin, show.Episodes[0].ItemId, null, null, false, uiLanguage: "de");
        Assert.Null(registry.Find(off.SessionId)!.Decision.SubtitleStreamId);
        Assert.Equal(show.Episodes[0].Japanese, registry.Find(off.SessionId)!.Decision.AudioStreamId);
        await using (var db = await host.DbAsync(Ct))
            Assert.Equal(SubtitleMode.Off, (await db.UserShowPrefs.SingleAsync(p => p.UserId == admin.UserId, Ct)).SubtitleMode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Subtitle_language_set_for_a_show_wins_over_the_user_preference(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var show = await AddShowAsync(host, admin);
        var registry = host.Service<ISessionRegistry>();
        var url = $"/api/v1/items/{show.ShowId}/playback-prefs";
        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, "/api/v1/users/me", admin.AccessToken,
            new { playbackPrefs = new { subtitleMode = "always", subtitleLang = "ger" } }, Ct)).StatusCode);

        var empty = await ReadPrefsAsync(await host.SendAsync(HttpMethod.Get, url, admin.AccessToken, Ct));
        Assert.Equal(new ShowPrefsView(), empty);
        var user = await DecideEpisodeAsync(host, admin, show.Episodes[0].ItemId, null, null, false, uiLanguage: "de");
        Assert.Equal(show.Episodes[0].German, registry.Find(user.SessionId)!.Decision.SubtitleStreamId);

        // Englische Untertitel nur für diese Serie (D83), BCP 47 wird auf ISO 639-2/B normalisiert.
        var put = await host.SendJsonAsync(HttpMethod.Put, url, admin.AccessToken, new { subtitleLang = "en" }, Ct);
        Assert.Equal(new ShowPrefsView(SubtitleLang: "eng"), await ReadPrefsAsync(put));
        Assert.Equal(new ShowPrefsView(SubtitleLang: "eng"), await ReadPrefsAsync(await host.SendAsync(HttpMethod.Get, url, admin.AccessToken, Ct)));
        var showWide = await DecideEpisodeAsync(host, admin, show.Episodes[1].ItemId, null, null, false, uiLanguage: "de");
        Assert.Equal(show.Episodes[1].EnglishSubtitle, registry.Find(showWide.SessionId)!.Decision.SubtitleStreamId);

        // Alles null → Zeile weg, wieder die Präferenz des Users.
        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, url, admin.AccessToken, new { }, Ct)).StatusCode);
        await using (var db = await host.DbAsync(Ct))
            Assert.False(await db.UserShowPrefs.AnyAsync(p => p.ShowId == show.ShowId, Ct));

        var unknown = await host.SendJsonAsync(HttpMethod.Put, url, admin.AccessToken, new { subtitleLang = "xx-unknown" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        var episode = await host.SendJsonAsync(HttpMethod.Put, $"/api/v1/items/{show.Episodes[0].ItemId}/playback-prefs", admin.AccessToken,
            new { subtitleLang = "eng" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, episode.StatusCode);
        var missing = await host.SendAsync(HttpMethod.Get, $"/api/v1/items/{Guid.NewGuid()}/playback-prefs", admin.AccessToken, Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    private static async Task<ShowPrefsView> ReadPrefsAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return JsonSerializer.Deserialize<ShowPrefsView>(await response.Content.ReadAsStringAsync(Ct), PlaybackHarness.Json)!;
    }

    [Fact]
    public async Task A_file_over_one_gigabyte_streams_in_parts_without_memory_growth()
    {
        var (host, admin) = await PlaybackHarness.StartAsync(DatabaseKind.Sqlite, postgres, Ct);
        await using var _ = host;
        var (libraryId, folder) = await PlaybackHarness.AddMovieLibraryAsync(host, admin, Ct);
        var path = Path.Combine(folder, "big.mp4");
        const long size = (1L << 30) + 12_345;
        await using (var sparse = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        {
            sparse.SetLength(size);
            sparse.Position = size - 4;
            await sparse.WriteAsync("tail"u8.ToArray(), Ct);
        }
        var itemId = await AddRowsAsync(host, libraryId, path, size);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct, profile: Profiles.Browser);
        Assert.Equal(PlaybackMode.DirectPlay, decided.Mode);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        const long part = 128L << 20;
        var buffer = new byte[1 << 16];
        long total = 0;
        byte[] last = [];
        for (long offset = 0; offset < size; offset += part)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/" + decided.StreamUrl);
            request.Headers.Range = new RangeHeaderValue(offset, Math.Min(offset + part, size) - 1);
            using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            await using var body = await response.Content.ReadAsStreamAsync(Ct);
            int read;
            while ((read = await body.ReadAsync(buffer, Ct)) > 0)
            {
                total += read;
                if (total == size)
                    last = buffer[(read - 4)..read];
            }
            var grown = GC.GetTotalMemory(forceFullCollection: false) - baseline;
            Assert.True(grown < 256L << 20, $"Memory grew by {grown >> 20} MB after {total >> 20} MB.");
        }
        Assert.Equal(size, total);
        Assert.Equal("tail"u8.ToArray(), last);
        var after = GC.GetTotalMemory(forceFullCollection: true) - baseline;
        Assert.True(after < 64L << 20, $"Memory grew by {after >> 20} MB.");
    }

    private static async Task<HttpResponseMessage> GetAsync(AuthHost host, string relative, Action<HttpRequestMessage>? configure = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/" + relative);
        configure?.Invoke(request);
        var response = await host.Client.SendAsync(request, Ct);
        await response.Content.LoadIntoBufferAsync(Ct);
        return response;
    }

    private static async Task<Guid> AddRowsAsync(AuthHost host, Guid libraryId, string path, long size)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = await host.DbAsync(Ct);
        var folderId = await db.LibraryFolders.Where(f => f.LibraryId == libraryId).Select(f => f.Id).SingleAsync(Ct);
        var item = new Item { LibraryId = libraryId, Kind = ItemKind.Movie, Title = "Big", SortTitle = "Big", AddedAt = now, CreatedAt = now, UpdatedAt = now };
        var version = new MediaVersion { ItemId = item.Id, Container = "mp4", Height = 1080, VideoRange = "SDR" };
        var file = new MediaFile { MediaVersionId = version.Id, Path = path, MTime = now, Size = size, LibraryFolderId = folderId };
        db.AddRange(item, version, file,
            new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264", Profile = "High", BitDepth = 8 },
            new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "eng" });
        await db.SaveChangesAsync(Ct);
        return item.Id;
    }

    private static async Task<DecideResponse> DecideEpisodeAsync(AuthHost host, AuthTokens tokens, Guid itemId, Guid? audio, Guid? subtitle, bool off,
        string? uiLanguage = null)
    {
        var response = await PlaybackHarness.SendDecideAsync(host, tokens, new
        {
            itemId, deviceProfile = Profiles.Mkv, audioStreamId = audio, subtitleStreamId = subtitle, subtitleOff = off, uiLanguage,
        }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return JsonSerializer.Deserialize<DecideResponse>(await response.Content.ReadAsStringAsync(Ct), PlaybackHarness.Json)!;
    }

    private sealed record Episode(Guid ItemId, Guid English, Guid Japanese, Guid German, Guid EnglishSubtitle);

    private sealed record Show(Guid ShowId, IReadOnlyList<Episode> Episodes);

    /// <summary>Serienbibliothek mit Serie, Staffel und zwei Folgen ohne echte Dateien: Audio eng (Default) und jpn, SRT ger und eng.</summary>
    private static async Task<Show> AddShowAsync(AuthHost host, AuthTokens admin)
    {
        var folder = Path.Combine(host.Database.Root, "media", "shows");
        Directory.CreateDirectory(folder);
        var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/libraries", admin.AccessToken,
            new { name = "Shows", type = "shows", folders = new[] { folder } }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var libraryId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        var now = DateTimeOffset.UtcNow;
        Item NewItem(ItemKind kind, string title, Guid? parent, int? index) => new()
        {
            LibraryId = libraryId, Kind = kind, Title = title, SortTitle = title, ParentId = parent, IndexNumber = index, AddedAt = now, CreatedAt = now, UpdatedAt = now,
        };
        var show = NewItem(ItemKind.Show, "Serie", null, null);
        var season = NewItem(ItemKind.Season, "Staffel 1", show.Id, 1);
        await using var db = await host.DbAsync(Ct);
        db.AddRange(show, season);
        var episodes = new List<Episode>();
        for (var i = 1; i <= 2; i++)
        {
            var episode = NewItem(ItemKind.Episode, $"Folge {i}", season.Id, i);
            var version = new MediaVersion { ItemId = episode.Id, Container = "mkv", Height = 720, VideoRange = "SDR" };
            var file = new MediaFile { MediaVersionId = version.Id, Path = Path.Combine(folder, $"e{i}.mkv"), MTime = now, Size = 1 };
            var english = new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "eng", IsDefault = true };
            var japanese = new MediaStream { MediaFileId = file.Id, Index = 2, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "jpn" };
            var german = new MediaStream { MediaFileId = file.Id, Index = 3, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "ger" };
            var englishSubtitle = new MediaStream { MediaFileId = file.Id, Index = 4, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "eng" };
            db.AddRange(episode, version, file, english, japanese, german, englishSubtitle,
                new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" });
            episodes.Add(new Episode(episode.Id, english.Id, japanese.Id, german.Id, englishSubtitle.Id));
        }
        await db.SaveChangesAsync(Ct);
        return new Show(show.Id, episodes);
    }
}
