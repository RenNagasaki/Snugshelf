using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// Server-localized problems of the requests (D173, VIEWS.md 4.5 and 9.3): the <c>detail</c> of a site key with an argument
/// and of a default in German and English by <c>User.Locale</c> and by <c>Accept-Language</c>, and the <c>errors</c> of the
/// <c>createRequest</c> submit target keyed by the body path its form field uses. Both providers.
/// </summary>
public sealed class RequestProblemTextTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Problem(HttpStatusCode Status, string? Code, string? Detail, IReadOnlyDictionary<string, string> Errors);

    private const string ReasonDe = "Der Grund hat höchstens 500 Zeichen. Kürze ihn.";
    private const string ReasonEn = "The reason has at most 500 characters. Shorten it.";
    private const string NotFoundDe = "Diese Anfrage gibt es nicht mehr. Lade die Seite neu.";
    private const string NotFoundEn = "This request no longer exists. Reload the page.";

    private static async Task<Problem> SendAsync(RequestRig rig, HttpMethod method, string path, object? body, Guid? user, string? language = null)
    {
        using var request = new HttpRequestMessage(method, "/api/v1" + path) { Content = body is null ? null : JsonContent.Create(body, options: ArrTestHost.Json) };
        request.Headers.Authorization = user is { } id ? TestAuth.User(id) : TestAuth.Admin(rig.AdminId);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await rig.Running.Client.SendAsync(request, Ct);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        string? Read(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var errors = root.TryGetProperty("errors", out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new Problem(response.StatusCode, Read("code"), Read("detail"), errors);
    }

    private static async Task SetAdminLocaleAsync(RequestRig rig, string? locale)
    {
        await using var db = await rig.ContextAsync();
        await db.Users.Where(u => u.Id == rig.AdminId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Locale, locale), Ct);
    }

    private static Task<Problem> DeclineWithLongReasonAsync(RequestRig rig, string? language = null) =>
        SendAsync(rig, HttpMethod.Post, $"/requests/{Guid.NewGuid()}/decline", new { version = 1, reason = new string('x', MediaRequest.MaxDeclineReasonLength + 1) }, null, language);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_site_key_with_an_argument_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);

        await SetAdminLocaleAsync(rig, "de");
        var byLocale = await DeclineWithLongReasonAsync(rig);
        await SetAdminLocaleAsync(rig, "en");
        var localeBeatsHeader = await DeclineWithLongReasonAsync(rig, "de");
        await SetAdminLocaleAsync(rig, null);
        var headerGerman = await DeclineWithLongReasonAsync(rig, "de");
        var headerEnglish = await DeclineWithLongReasonAsync(rig, "en");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", ReasonDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(ReasonEn, localeBeatsHeader.Detail);
        Assert.Equal(ReasonDe, headerGerman.Detail);
        Assert.Equal(ReasonEn, headerEnglish.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_default_text_follows_the_user_language_before_the_header(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var german = await rig.UserAsync("anna", u => u.Locale = "de");
        var english = await rig.UserAsync("ben", u => u.Locale = "en");
        var unset = await rig.UserAsync("cleo");

        var byLocale = await SendAsync(rig, HttpMethod.Get, $"/requests/{Guid.NewGuid()}", null, german);
        var localeBeatsHeader = await SendAsync(rig, HttpMethod.Get, $"/requests/{Guid.NewGuid()}", null, english, "de");
        var headerGerman = await SendAsync(rig, HttpMethod.Get, $"/requests/{Guid.NewGuid()}", null, unset, "de");
        var headerEnglish = await SendAsync(rig, HttpMethod.Get, $"/requests/{Guid.NewGuid()}", null, unset, "en");

        Assert.Equal((HttpStatusCode.NotFound, "media_request.not_found", NotFoundDe), (byLocale.Status, byLocale.Code, byLocale.Detail));
        Assert.Equal(NotFoundEn, localeBeatsHeader.Detail);
        Assert.Equal(NotFoundDe, headerGerman.Detail);
        Assert.Equal(NotFoundEn, headerEnglish.Detail);
        Assert.Empty(headerEnglish.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task CreateRequest_names_the_seasons_of_a_movie(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var user = await rig.UserAsync("anna", u => u.Locale = "de");

        var problem = await SendAsync(rig, HttpMethod.Post, "/requests", new { kind = "movie", catalogueId = "tmdb:603", is4K = false, seasons = new[] { 1 } }, user);

        const string expected = "Ein Film hat keine Staffeln. Frag ihn ohne Staffeln an.";
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", expected), (problem.Status, problem.Code, problem.Detail));
        Assert.Equal(new Dictionary<string, string> { ["seasons"] = expected }, problem.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task CreateRequest_names_a_root_folder_the_radarr_backend_refuses(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var user = await rig.UserAsync("anna", u => { u.CanRequestAdvanced = true; u.Locale = "en"; });

        var problem = await SendAsync(rig, HttpMethod.Post, "/requests", new { kind = "movie", catalogueId = "tmdb:603", is4K = false, rootFolderPath = "   " }, user);

        const string expected = "The root folder is empty or longer than 2048 characters. Choose one from the list.";
        Assert.Equal((HttpStatusCode.BadRequest, ArrSeam.OverridesInvalid, expected), (problem.Status, problem.Code, problem.Detail));
        Assert.Equal(new Dictionary<string, string> { ["rootFolderPath"] = expected }, problem.Errors);
        Assert.Empty(await rig.RowsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task CreateRequest_names_every_advanced_field_a_backend_without_advanced_options_refuses(DatabaseKind kind)
    {
        var shop = new FakeRequestBackend();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => FakeRequestBackend.Register(s, shop));
        await rig.ShopServiceAsync(ExternalContentKinds.Movie);
        var user = await rig.UserAsync("anna", u => { u.CanRequestAdvanced = true; u.Locale = "de"; });

        var problem = await SendAsync(rig, HttpMethod.Post, "/requests",
            new { kind = "movie", catalogueId = "tmdb:603", is4K = false, qualityProfileId = 6, tags = new[] { 3 } }, user);

        const string expected = "Für dieses Anfrageziel lassen sich Qualitätsprofil, Stammordner und Tags nicht wählen. Lass diese Angaben leer.";
        Assert.Equal((HttpStatusCode.BadRequest, "media_request.advanced_unsupported", expected), (problem.Status, problem.Code, problem.Detail));
        Assert.Equal(new Dictionary<string, string> { ["qualityProfileId"] = expected, ["tags"] = expected }, problem.Errors);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_season_quota_names_the_seasons_left(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.SonarrAsync();
        var user = await rig.UserAsync("anna", u => { u.Locale = "en"; u.ShowQuotaLimit = 2; u.ShowQuotaDays = 7; });
        await rig.AddRowAsync(user, r => { r.Kind = DiscoverKind.Show; r.Seasons = [1]; r.CatalogueKey = "77"; });

        var problem = await SendAsync(rig, HttpMethod.Post, "/requests", new { kind = "show", catalogueId = "tmdb:1399", is4K = false, seasons = new[] { 1, 2, 3 } }, user);

        Assert.Equal((HttpStatusCode.Conflict, "media_request.quota_exceeded", "Your season quota allows only 1 more season. Choose fewer seasons or wait."),
            (problem.Status, problem.Code, problem.Detail));
    }
}
