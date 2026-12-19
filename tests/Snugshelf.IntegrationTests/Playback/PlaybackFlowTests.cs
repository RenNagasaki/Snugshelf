using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Verträge der Wiedergabe (M3 Welle 0b, D81) gegen den Durchstich: <c>decide</c> → Session → <c>/files</c> über den
/// <c>MediaSessionFilter</c> (§10: fremde Datei 403, beendete Session 401), Progress, <c>GET</c>/<c>DELETE /sessions</c>,
/// Ersetzen je Device (H-4), Meldungen der DB ans Register (B-4) und die Aufrufstellen von <c>IGenerationRaisedStep</c> (B-5).
/// </summary>
public sealed class PlaybackFlowTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonSerializerOptions Json => PlaybackHarness.Json;

    private static object Profile => Profiles.Mkv;

    private Task<(AuthHost Host, AuthTokens Admin)> StartAsync(DatabaseKind kind, Action<IServiceCollection>? extra = null) =>
        PlaybackHarness.StartAsync(kind, postgres, Ct, extra);

    private static Task<PlaybackMedia> AddMovieAsync(AuthHost host, AuthTokens admin) => PlaybackHarness.AddMovieAsync(host, admin, Ct);

    private static Task<DecideResponse> DecideAsync(AuthHost host, AuthTokens tokens, Guid itemId, Guid? sessionId = null) =>
        PlaybackHarness.DecideAsync(host, tokens, itemId, Ct, sessionId);

    private static Task<HttpResponseMessage> GetAnonymousAsync(AuthHost host, string relative) => PlaybackHarness.GetAnonymousAsync(host, relative, Ct);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Decide_starts_a_session_whose_file_url_passes_the_media_filter(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var media = await AddMovieAsync(host, admin);

        var decided = await DecideAsync(host, admin, media.ItemId);

        Assert.Equal(PlaybackMode.DirectPlay, decided.Mode);
        Assert.StartsWith($"api/v1/files/{media.FileId}?st=", decided.StreamUrl, StringComparison.Ordinal);
        var track = Assert.Single(decided.Subtitles);
        Assert.Equal(media.SubtitleId, track.StreamId);
        Assert.Equal("en", track.Language);
        // Die Testdatei gibt es nicht auf der Platte (AddMovieAsync): 404 nach bestandener Prüfung, Auslieferung mit Range in
        // Direct/DirectPlayTests. Fremde Datei derselben Session: 403.
        Assert.Equal(HttpStatusCode.NotFound, (await GetAnonymousAsync(host, decided.StreamUrl)).StatusCode);
        var token = decided.StreamUrl[(decided.StreamUrl.IndexOf("st=", StringComparison.Ordinal) + 3)..];
        var foreign = await GetAnonymousAsync(host, $"api/v1/files/{media.OtherFileId}?st={token}");
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(PlaybackErrors.NotInSession, await AuthHost.CodeAsync(foreign, Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAnonymousAsync(host, track.Url)).StatusCode);
        var broken = await GetAnonymousAsync(host, $"api/v1/files/{media.FileId}?st=s1.broken");
        Assert.Equal(HttpStatusCode.Unauthorized, broken.StatusCode);
        Assert.Equal("media.token_invalid", await AuthHost.CodeAsync(broken, Ct));

        var progress = await host.SendJsonAsync(HttpMethod.Post, $"/api/v1/sessions/{decided.SessionId}/progress", admin.AccessToken,
            new { positionTicks = 42, paused = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
        var activity = await host.SendAsync(HttpMethod.Get, "/api/v1/activity", admin.AccessToken, Ct);
        var listed = (await activity.Content.ReadFromJsonAsync<List<ActivityView>>(Json, Ct))!;
        Assert.Equal(42, Assert.Single(listed).PositionTicks);

        var stop = await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{decided.SessionId}", admin.AccessToken, Ct);
        Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        var ended = await GetAnonymousAsync(host, decided.StreamUrl);
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Assert.Equal(PlaybackErrors.SessionEnded, await AuthHost.CodeAsync(ended, Ct));
        var view = (await (await host.SendAsync(HttpMethod.Get, $"/api/v1/sessions/{decided.SessionId}", admin.AccessToken, Ct))
            .Content.ReadFromJsonAsync<SessionView>(Json, Ct))!;
        Assert.Equal(SessionState.Ended, view.State);
        Assert.Equal(SessionEndReason.Stopped, view.EndReason);

        // Der Fortschritt kam über den Schreibpuffer in die DB.
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(42, (await db.PlaybackSessions.SingleAsync(s => s.Id == decided.SessionId, Ct)).PositionTicks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_decide_of_the_device_replaces_the_session_and_a_session_id_keeps_it(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var media = await AddMovieAsync(host, admin);

        var first = await DecideAsync(host, admin, media.ItemId);
        var same = await DecideAsync(host, admin, media.ItemId, first.SessionId);
        var second = await DecideAsync(host, admin, media.ItemId);

        Assert.Equal(first.SessionId, same.SessionId);
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAnonymousAsync(host, first.StreamUrl)).StatusCode);
        var view = (await (await host.SendAsync(HttpMethod.Get, $"/api/v1/sessions/{first.SessionId}", admin.AccessToken, Ct))
            .Content.ReadFromJsonAsync<SessionView>(Json, Ct))!;
        Assert.Equal(SessionEndReason.Replaced, view.EndReason);
        var replaced = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/playback/decide", admin.AccessToken,
            new { itemId = media.ItemId, sessionId = first.SessionId, deviceProfile = Profile }, Ct);
        Assert.Equal(PlaybackErrors.SessionNotReplaceable, await AuthHost.CodeAsync(replaced, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_logout_a_new_login_of_the_same_device_can_play_again(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var media = await AddMovieAsync(host, admin);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", admin.AccessToken, Ct)).StatusCode);
        host.Clock.Advance(TimeSpan.FromSeconds(1));

        var again = await host.LoginAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, Ct, admin.DeviceId);
        var old = await PlaybackHarness.SendDecideAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profile }, Ct);
        var decided = await DecideAsync(host, again, media.ItemId);

        // D56: Die Anmeldung behält das Device, AccessRevokedAt bleibt stehen. Nur Tokens von vor dem Logout sind gesperrt.
        Assert.Equal(admin.DeviceId, again.DeviceId);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        Assert.Equal("auth.token_revoked", await AuthHost.CodeAsync(old, Ct));
        Assert.Equal(PlaybackMode.DirectPlay, decided.Mode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_simultaneous_starts_of_a_device_leave_one_open_session(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var media = await AddMovieAsync(host, admin);
        var store = host.Service<PlaybackSessionStore>();
        var decision = new PlaybackDecision(PlaybackMode.DirectPlay, [], null, null, null, false);
        var start = new PlaybackStart(admin.UserId, admin.DeviceId, media.ItemId, media.VersionId, decision, false, null, null);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => store.StartAsync(start, Ct)));

        Assert.All(results, r => Assert.True(r.Value is not null || r.Failure?.Code == PlaybackErrors.SessionConflict, r.Failure?.Code));
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, await db.PlaybackSessions.CountAsync(s => s.EndedAt == null, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_ends_its_session_in_the_registry_without_restart(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var media = await AddMovieAsync(host, admin);
        var user = await host.CreateUserAsync("viewer", "correct horse battery", UserRole.User, Ct);
        var tokens = await host.LoginAsync("viewer", "correct horse battery", Ct);
        var registry = host.Service<ISessionRegistry>();
        var started = await registry.StartOrReplaceAsync(new PlaybackStart(user.Id, tokens.DeviceId, media.ItemId, media.VersionId,
            new PlaybackDecision(PlaybackMode.DirectPlay, [], null, null, null, false), false, null, null), Ct);
        var sessionId = started.Value!.SessionId;
        Assert.Equal(SessionLivenessState.Alive, (await registry.CheckAsync(sessionId, Ct)).State);

        var deleted = await host.Service<UserAdminService>().DeleteAsync(admin.UserId, user.Id, purgeHistory: false, null, Ct);

        Assert.Null(deleted.Code);
        var liveness = await registry.CheckAsync(sessionId, Ct);
        Assert.Equal(SessionLivenessState.Ended, liveness.State);
        Assert.Equal(SessionEndReason.Revoked, liveness.EndReason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Generation_raised_steps_run_at_every_revocation_site(DatabaseKind kind)
    {
        var steps = new RecordingStep();
        var (host, admin) = await StartAsync(kind, s => s.AddSingleton<IGenerationRaisedStep>(steps));
        await using var _ = host;
        var user = await host.CreateUserAsync("viewer", "correct horse battery", UserRole.User, Ct);
        var tokens = await host.LoginAsync("viewer", "correct horse battery", Ct);

        // Eigener Passwortwechsel: das aufrufende Device bleibt.
        var changed = await host.SendJsonAsync(HttpMethod.Put, "/api/v1/users/me/password", tokens.AccessToken,
            new { currentPassword = "correct horse battery", newPassword = "another horse battery" }, Ct);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(RevocationScope.User(user.Id, tokens.DeviceId), steps.Take());

        tokens = await host.LoginAsync("viewer", "another horse battery", Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", tokens.AccessToken, Ct)).StatusCode);
        Assert.Equal(RevocationScope.Device(user.Id, tokens.DeviceId), steps.Take());

        tokens = await host.LoginAsync("viewer", "another horse battery", Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout-all", tokens.AccessToken, Ct)).StatusCode);
        Assert.Equal(RevocationScope.User(user.Id), steps.Take());

        // Reuse-Erkennung über RevokeDeviceAsync.
        tokens = await host.LoginAsync("viewer", "another horse battery", Ct);
        await host.RefreshAsync(tokens.RefreshToken, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.RefreshResponseAsync(tokens.RefreshToken, Ct)).StatusCode);
        Assert.Equal(RevocationScope.Device(user.Id, tokens.DeviceId), steps.Take());

        var users = host.Service<UserAdminService>();
        Assert.Null((await users.DisableAsync(admin.UserId, user.Id, null, Ct)).Code);
        Assert.Equal(RevocationScope.User(user.Id), steps.Take());
        Assert.Null((await users.EnableAsync(admin.UserId, user.Id, null, Ct)).Code);
        Assert.Null(steps.TakeOrNull());

        await users.ChangeRoleAsync(admin.UserId, user.Id, UserRole.Admin, null, Ct);
        Assert.Null(steps.TakeOrNull());
        await users.ChangeRoleAsync(admin.UserId, user.Id, UserRole.User, null, Ct);
        Assert.Equal(RevocationScope.User(user.Id), steps.Take());

        var code = (await users.CreateResetCodeAsync(admin.UserId, user.Id, null, Ct)).Value!.Code;
        var reset = await host.Client.PostAsJsonAsync("/api/v1/auth/reset", new { code, password = "third horse battery" }, Ct);
        Assert.True(reset.IsSuccessStatusCode, await reset.Content.ReadAsStringAsync(Ct));
        Assert.Equal(RevocationScope.User(user.Id), steps.Take());

        var rotate = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/admin/keys/rotate", admin.AccessToken,
            new { password = "correct horse battery", revokeLogins = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
        Assert.Equal(RevocationScope.Everyone, steps.Take());

        // Löschen ruft keinen Schritt (der Löschschritt räumt Sessions ab, N-3).
        Assert.Null((await users.DeleteAsync(admin.UserId, user.Id, purgeHistory: false, null, Ct)).Code);
        Assert.Null(steps.TakeOrNull());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cli_rotation_runs_the_steps_in_the_database_part(DatabaseKind kind)
    {
        var (host, _) = await StartAsync(kind);
        await using var __ = host;
        var steps = new RecordingStep();
        await using var db = await host.DbAsync(Ct);
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        var users = await AuthRevocation.RaiseAllGenerationsInDatabaseAsync(db, [steps], Ct);

        Assert.True(users >= 1);
        Assert.Equal(RevocationScope.Everyone, steps.Take());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Playback_limits_and_own_preferences_are_validated_and_audited(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var user = await host.CreateUserAsync("viewer", "correct horse battery", UserRole.User, Ct);

        var negative = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{user.Id}", admin.AccessToken, new { maxStreams = -1 }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        var patched = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{user.Id}", admin.AccessToken,
            new { maxStreams = 2, maxRemoteBitrate = 8_000_000 }, Ct);
        var view = (await patched.Content.ReadFromJsonAsync<UserView>(Json, Ct))!;
        Assert.Equal(2, view.MaxStreams);
        Assert.Equal(8_000_000, view.MaxRemoteBitrate);
        await using (var db = await host.DbAsync(Ct))
        {
            var audit = await db.SecurityAudits.Where(a => a.Kind == SecurityAuditKind.UserRestrictionsChanged).SingleAsync(Ct);
            Assert.Contains("maxStreams", audit.Detail, StringComparison.Ordinal);
            Assert.Contains("maxRemoteBitrate", audit.Detail, StringComparison.Ordinal);
        }

        var tokens = await host.LoginAsync("viewer", "correct horse battery", Ct);
        var invalid = await host.SendJsonAsync(HttpMethod.Put, "/api/v1/users/me", tokens.AccessToken,
            new { playbackPrefs = new { audioLang = "klingon-x" } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var saved = await host.SendJsonAsync(HttpMethod.Put, "/api/v1/users/me", tokens.AccessToken,
            new { playbackPrefs = new { audioLang = "deu", subtitleMode = "foreignAudio", maxQuality = "1080p" } }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var me = (await (await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", tokens.AccessToken, Ct))
            .Content.ReadFromJsonAsync<UserView>(Json, Ct))!;
        Assert.Equal(new PlaybackPrefs("ger", SubtitleMode.ForeignAudio, null, "1080p"), me.PlaybackPrefs);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Decide_with_only_the_session_keeps_its_tracks_without_writing_series_preferences(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var show = await PlaybackHarness.AddShowAsync(host, admin, [1], Ct);
        var episode = show.Episodes[0].ItemId;
        var opened = await DecideAsync(host, admin, episode);
        var japanese = opened.AudioTracks.Single(t => t.Language == "ja").StreamId;
        var german = opened.SubtitleTracks.Single(t => t.Language == "de").StreamId;

        var chosen = await DecideBodyAsync(host, admin,
            new { itemId = episode, sessionId = opened.SessionId, audioStreamId = japanese, subtitleStreamId = german, deviceProfile = Profile });
        await SetShowPrefsAsync(host, show.ShowId, "eng", SubtitleMode.Off, null);
        var quality = await DecideBodyAsync(host, admin,
            new { itemId = episode, sessionId = opened.SessionId, maxBitrate = 4_000_000, deviceProfile = Profile });

        Assert.Equal((japanese, german), (chosen.AudioStreamId, chosen.SubtitleStreamId));
        Assert.Equal(opened.SessionId, quality.SessionId);
        Assert.Equal((japanese, german), (quality.AudioStreamId, quality.SubtitleStreamId));
        Assert.Equal(("eng", SubtitleMode.Off, (string?)null), await ShowPrefsAsync(host, show.ShowId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Naming_one_track_keeps_the_other_and_subtitles_off_stay_off(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var show = await PlaybackHarness.AddShowAsync(host, admin, [1], Ct);
        var episode = show.Episodes[0].ItemId;
        var off = await DecideBodyAsync(host, admin, new { itemId = episode, subtitleOff = true, deviceProfile = Profile });
        var english = off.AudioTracks.Single(t => t.Language == "en").StreamId;
        var japanese = off.AudioTracks.Single(t => t.Language == "ja").StreamId;
        await SetShowPrefsAsync(host, show.ShowId, null, SubtitleMode.Always, "ger");

        var switched = await DecideBodyAsync(host, admin,
            new { itemId = episode, sessionId = off.SessionId, audioStreamId = japanese, deviceProfile = Profile });

        Assert.Equal((english, (Guid?)null), (off.AudioStreamId, off.SubtitleStreamId));
        Assert.Equal((japanese, (Guid?)null), (switched.AudioStreamId, switched.SubtitleStreamId));
        Assert.Equal(("jpn", SubtitleMode.Always, "ger"), await ShowPrefsAsync(host, show.ShowId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Session_tracks_that_left_the_version_fall_back_to_the_normal_selection(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var show = await PlaybackHarness.AddShowAsync(host, admin, [1], Ct);
        var episode = show.Episodes[0].ItemId;
        var opened = await DecideAsync(host, admin, episode);
        var english = opened.AudioTracks.Single(t => t.Language == "en").StreamId;
        var japanese = opened.AudioTracks.Single(t => t.Language == "ja").StreamId;
        var german = opened.SubtitleTracks.Single(t => t.Language == "de").StreamId;
        await DecideBodyAsync(host, admin,
            new { itemId = episode, sessionId = opened.SessionId, audioStreamId = japanese, subtitleStreamId = german, deviceProfile = Profile });
        await using (var db = await host.DbAsync(Ct))
        {
            db.MediaStreams.RemoveRange(await db.MediaStreams.Where(s => s.Id == japanese || s.Id == german).ToListAsync(Ct));
            db.UserShowPrefs.RemoveRange(await db.UserShowPrefs.ToListAsync(Ct));
            await db.SaveChangesAsync(Ct);
        }

        var again = await DecideBodyAsync(host, admin, new { itemId = episode, sessionId = opened.SessionId, deviceProfile = Profile });

        Assert.Equal(opened.SessionId, again.SessionId);
        Assert.Equal((english, (Guid?)null), (again.AudioStreamId, again.SubtitleStreamId));
    }

    private static async Task<DecideResponse> DecideBodyAsync(AuthHost host, AuthTokens tokens, object body)
    {
        var response = await PlaybackHarness.SendDecideAsync(host, tokens, body, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<DecideResponse>(Json, Ct))!;
    }

    private static async Task SetShowPrefsAsync(AuthHost host, Guid showId, string? audioLang, SubtitleMode? subtitleMode, string? subtitleLang)
    {
        await using var db = await host.DbAsync(Ct);
        var prefs = await db.UserShowPrefs.SingleOrDefaultAsync(p => p.ShowId == showId, Ct);
        if (prefs is null)
        {
            var userId = await db.Users.Where(u => u.Name == PlaybackHarness.AdminName).Select(u => u.Id).SingleAsync(Ct);
            prefs = new UserShowPrefs { UserId = userId, ShowId = showId };
            db.UserShowPrefs.Add(prefs);
        }
        (prefs.AudioLang, prefs.SubtitleMode, prefs.SubtitleLang) = (audioLang, subtitleMode, subtitleLang);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<(string? AudioLang, SubtitleMode? SubtitleMode, string? SubtitleLang)> ShowPrefsAsync(AuthHost host, Guid showId)
    {
        await using var db = await host.DbAsync(Ct);
        var prefs = await db.UserShowPrefs.AsNoTracking().SingleAsync(p => p.ShowId == showId, Ct);
        return (prefs.AudioLang, prefs.SubtitleMode, prefs.SubtitleLang);
    }

    /// <summary>Merkt sich die Reichweiten der Aufrufe.</summary>
    private sealed class RecordingStep : IGenerationRaisedStep
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<RevocationScope> _calls = new();

        public string Name => "test";

        public Task ApplyAsync(SnugshelfDbContext db, RevocationScope scope, CancellationToken cancellationToken)
        {
            _calls.Enqueue(scope);
            return Task.CompletedTask;
        }

        public RevocationScope Take() => TakeOrNull() ?? throw new Xunit.Sdk.XunitException("no call");

        public RevocationScope? TakeOrNull()
        {
            var scope = _calls.TryDequeue(out var value) ? value : null;
            Assert.True(_calls.IsEmpty, "more than one call");
            return scope;
        }
    }
}
