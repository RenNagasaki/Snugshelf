using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Server-localized problems of Live TV (D173, VIEWS.md 4.5 and 9.3): the <c>detail</c> of a site key with an argument and
/// of a default in German and English by <c>User.Locale</c> and by <c>Accept-Language</c>, and the <c>errors</c> of the
/// three form targets <c>createChannel</c>, <c>updateChannel</c> and <c>replaceChannelSchedule</c> keyed by the form
/// field name beside the extension <c>field</c>, and the stream limit hit through a live play keeps its playback text.
/// Both providers.
/// </summary>
public sealed class LiveTvProblemTextTests(PostgresFixture postgres)
{
    private sealed record Problem(HttpStatusCode Status, string? Code, string? Detail, string? Field, IReadOnlyDictionary<string, string> Errors);

    private const string NumberDe = "Die Sendernummer muss mindestens 1 sein. Ändere die Nummer.";
    private const string NumberEn = "The channel number must be at least 1. Change the number.";
    private const string NotFoundDe = "Diesen Sender gibt es nicht oder du kannst ihn nicht sehen.";
    private const string NotFoundEn = "This channel does not exist or you cannot see it.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SetLocaleAsync(LiveTvApiRig rig, string? locale)
    {
        await using var lease = await rig.ContextAsync();
        await lease.Db.Users.Where(u => u.Id == rig.AdminId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
    }

    private static async Task<Problem> SendAsync(LiveTvApiRig rig, HttpMethod method, string url, object? body, string? language)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = TestAuth.Admin(rig.AdminId);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await rig.Host.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Read(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var errors = root.TryGetProperty("errors", out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new Problem(response.StatusCode, Read("code"), Read("detail"), Read("field"), errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_create_with_a_too_low_number_names_the_limit_at_the_field_in_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var body = LiveTvApiRig.CreateBody(number: 0);

        await SetLocaleAsync(rig, "de");
        var byLocale = await SendAsync(rig, HttpMethod.Post, "/channels", body, null);
        await SetLocaleAsync(rig, "en");
        var localeBeatsHeader = await SendAsync(rig, HttpMethod.Post, "/channels", body, "de");
        await SetLocaleAsync(rig, null);
        var headerGerman = await SendAsync(rig, HttpMethod.Post, "/channels", body, "de");
        var headerEnglish = await SendAsync(rig, HttpMethod.Post, "/channels", body, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", NumberDe, "number"), (byLocale.Status, byLocale.Code, byLocale.Detail, byLocale.Field));
        Assert.Equal(new Dictionary<string, string> { ["number"] = NumberDe }, byLocale.Errors);
        Assert.Equal(NumberEn, localeBeatsHeader.Detail);
        Assert.Equal(NumberDe, headerGerman.Detail);
        Assert.Equal(new Dictionary<string, string> { ["number"] = NumberEn }, headerEnglish.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_channel_answers_the_default_text_in_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var url = $"/channels/{Guid.CreateVersion7()}";

        await SetLocaleAsync(rig, "de");
        var byLocale = await SendAsync(rig, HttpMethod.Get, url, null, null);
        await SetLocaleAsync(rig, "en");
        var localeBeatsHeader = await SendAsync(rig, HttpMethod.Get, url, null, "de");
        await SetLocaleAsync(rig, null);
        var headerGerman = await SendAsync(rig, HttpMethod.Get, url, null, "de");
        var headerEnglish = await SendAsync(rig, HttpMethod.Get, url, null, "en");

        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound, NotFoundDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(NotFoundEn, localeBeatsHeader.Detail);
        Assert.Equal(NotFoundDe, headerGerman.Detail);
        Assert.Equal(NotFoundEn, headerEnglish.Detail);
        Assert.Empty(headerEnglish.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_update_with_an_unknown_time_zone_answers_errors_at_time_zone(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();
        var body = new { version = channel.Version, timeZone = "Mars/Olympus" };

        var german = await SendAsync(rig, HttpMethod.Patch, $"/channels/{channel.Id}", body, "de");
        var english = await SendAsync(rig, HttpMethod.Patch, $"/channels/{channel.Id}", body, "en");

        const string De = "Diese Zeitzone ist unbekannt. Gib eine wie „Europe/Berlin“ ein.";
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", De, "timeZone"), (german.Status, german.Code, german.Detail, german.Field));
        Assert.Equal(new Dictionary<string, string> { ["timeZone"] = De }, german.Errors);
        Assert.Equal(new Dictionary<string, string> { ["timeZone"] = "This is not a known time zone. Enter one like “Europe/Berlin”." }, english.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_schedule_with_an_out_of_range_count_answers_errors_at_the_dot_path_of_the_form_field(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();
        var entry = new { sourceKind = "movie", sourceItemId = Guid.CreateVersion7(), order = "chronological", playMode = "count", count = 101 };
        var schedule = new { version = 0, fillers = Array.Empty<object>(), blocks = new[] { new { days = new[] { "monday" }, startLocal = "06:00", entries = new[] { entry } } } };

        var german = await SendAsync(rig, HttpMethod.Put, $"/channels/{channel.Id}/schedule", schedule, "de");
        var english = await SendAsync(rig, HttpMethod.Put, $"/channels/{channel.Id}/schedule", schedule, "en");

        const string De = "Im Modus Anzahl muss die Anzahl zwischen 1 und 100 liegen. Ändere die Anzahl.";
        const string En = "In count mode, the count must be from 1 to 100. Change the count.";
        Assert.Equal((HttpStatusCode.BadRequest, LiveTvErrors.ScheduleInvalid, De, "blocks[0].entries[0].count"),
            (german.Status, german.Code, german.Detail, german.Field));
        Assert.Equal(new Dictionary<string, string> { ["blocks.0.entries.0.count"] = De }, german.Errors);
        Assert.Equal((En, "blocks[0].entries[0].count"), (english.Detail, english.Field));
        Assert.Equal(new Dictionary<string, string> { ["blocks.0.entries.0.count"] = En }, english.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_stream_limit_of_a_live_play_names_its_value_in_the_user_language(DatabaseKind kind)
    {
        await using var rig = await LiveViewerRig.StartAsync(kind, postgres);
        var user = rig.Play.Second;
        await rig.PatchUserAsync(user.UserId, new { maxStreams = 1 });
        var otherDevice = await PlaybackHarness.NewDeviceAsync(rig.Host, "second", Ct);
        await PlaybackHarness.DecideAsync(rig.Host, otherDevice, rig.Play.Movies[0].ItemId, Ct);

        async Task<(HttpStatusCode, string?, string?)> PlayAsync(string locale)
        {
            await using (var db = await rig.Host.DbAsync(Ct))
                await db.Users.Where(u => u.Id == user.UserId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
            using var response = await rig.PlayResponseAsync(user);
            var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            return (response.StatusCode, root.GetProperty("code").GetString(), root.GetProperty("detail").GetString());
        }

        var german = await PlayAsync("de");
        var english = await PlayAsync("en");

        Assert.Equal((HttpStatusCode.TooManyRequests, "playback.limit_reached",
            "Du kannst höchstens 1 Wiedergabe gleichzeitig laufen lassen. Beende eine andere Wiedergabe und versuch es noch einmal."), german);
        Assert.Equal((HttpStatusCode.TooManyRequests, "playback.limit_reached",
            "You can run at most 1 playback at the same time. Stop another playback and try again."), english);
    }
}
