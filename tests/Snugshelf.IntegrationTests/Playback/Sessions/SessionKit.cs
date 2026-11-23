using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.Server.Auth;

namespace Snugshelf.IntegrationTests.Playback.Sessions;

/// <summary>Helfer der Session-Tests (<c>m3-sessions</c>): Requests auf <c>/sessions</c>, Limits in der DB, zweiter Film.</summary>
internal static class SessionKit
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<SessionView> GetAsync(AuthHost host, AuthTokens tokens, Guid sessionId)
    {
        using var response = await host.SendAsync(HttpMethod.Get, $"/api/v1/sessions/{sessionId}", tokens.AccessToken, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<SessionView>(PlaybackHarness.Json, Ct))!;
    }

    public static Task<HttpResponseMessage> ProgressAsync(AuthHost host, AuthTokens tokens, Guid sessionId, long position, bool paused) =>
        host.SendJsonAsync(HttpMethod.Post, $"/api/v1/sessions/{sessionId}/progress", tokens.AccessToken, new { positionTicks = position, paused }, Ct);

    public static async Task<SessionView> ProgressOkAsync(AuthHost host, AuthTokens tokens, Guid sessionId, long position, bool paused)
    {
        using var response = await ProgressAsync(host, tokens, sessionId, position, paused);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<SessionView>(PlaybackHarness.Json, Ct))!;
    }

    public static Task<HttpResponseMessage> DecideAsync(AuthHost host, AuthTokens tokens, Guid itemId, Guid? sessionId = null, long? maxBitrate = null) =>
        PlaybackHarness.SendDecideAsync(host, tokens, new { itemId, sessionId, maxBitrate, deviceProfile = Profiles.Mkv }, Ct);

    public static async Task<DecideResponse> DecideOkAsync(AuthHost host, AuthTokens tokens, Guid itemId, Guid? sessionId = null, long? maxBitrate = null)
    {
        using var response = await DecideAsync(host, tokens, itemId, sessionId, maxBitrate);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<DecideResponse>(PlaybackHarness.Json, Ct))!;
    }

    public static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(code, await AuthHost.CodeAsync(response, Ct));
    }

    /// <summary>Medien-Request mit der URL aus <c>decide</c>: weder 401 noch 429 (die Auslieferung selbst gehört <c>m3-direct</c>).</summary>
    public static async Task AssertMediaPassesAsync(AuthHost host, string url)
    {
        using var response = await PlaybackHarness.GetAnonymousAsync(host, url, Ct);
        Assert.True(response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests),
            $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    public static async Task<HttpStatusCode> MediaStatusAsync(AuthHost host, string url)
    {
        using var response = await PlaybackHarness.GetAnonymousAsync(host, url, Ct);
        return response.StatusCode;
    }

    /// <summary>Grenzen direkt in der DB (wie nach <c>PATCH /users/{id}</c>, ohne Meldung ans Register): wirken ab dem nächsten <c>decide</c>.</summary>
    public static async Task SetLimitsAsync(AuthHost host, Guid userId, int? maxStreams, int? maxTranscodes = null)
    {
        await using var db = await host.DbAsync(Ct);
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.MaxStreams, maxStreams)
            .SetProperty(x => x.MaxTranscodes, maxTranscodes), Ct);
    }

    /// <summary>Zweiter Film in der Bibliothek von <paramref name="like"/> mit einer Version ohne echte Datei.</summary>
    public static async Task<Guid> AddSecondMovieAsync(AuthHost host, PlaybackMedia like)
    {
        await using var db = await host.DbAsync(Ct);
        var first = await db.Items.AsNoTracking().SingleAsync(i => i.Id == like.ItemId, Ct);
        var file = await db.MediaFiles.AsNoTracking().SingleAsync(f => f.Id == like.FileId, Ct);
        var now = DateTimeOffset.UtcNow;
        var item = new Item
        {
            LibraryId = first.LibraryId, Kind = ItemKind.Movie, Title = "Film 2", SortTitle = "Film 2", AddedAt = now, CreatedAt = now, UpdatedAt = now,
        };
        var version = new MediaVersion { ItemId = item.Id, Container = "mkv", Height = 1080 };
        var media = new MediaFile
        {
            MediaVersionId = version.Id, Path = Path.Combine(Path.GetDirectoryName(file.Path)!, "c.mkv"), MTime = now, Size = 1,
        };
        db.AddRange(item, version, media,
            new MediaStream { MediaFileId = media.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" },
            new MediaStream { MediaFileId = media.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Language = "deu" });
        await db.SaveChangesAsync(Ct);
        return item.Id;
    }

    /// <summary>Weiterer Admin mit eigener Anmeldung (Admins sehen jedes Item, ohne Bibliothekszugriff).</summary>
    public static async Task<AuthTokens> AddAdminAsync(AuthHost host, string name)
    {
        await host.CreateUserAsync(name, PlaybackHarness.AdminPassword, UserRole.Admin, Ct);
        return await host.LoginAsync(name, PlaybackHarness.AdminPassword, Ct);
    }

    /// <summary>Neue Anmeldung desselben Users = ein weiteres Device.</summary>
    public static Task<AuthTokens> NewDeviceAsync(AuthHost host, string name) => host.LoginAsync(name, PlaybackHarness.AdminPassword, Ct);

    /// <summary>Frisches Access-Token nach einem Uhrensprung über die 15 min hinaus.</summary>
    public static Task<AuthTokens> FreshAsync(AuthHost host, AuthTokens tokens) => host.RefreshAsync(tokens.RefreshToken, Ct);
}
