using System.Text.Json;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The six operations as the host calls them: JSON with every member in the order of the public schema, problems and redirects.</summary>
public sealed class AccountHandlersTests
{
    private readonly AccountFixture _fixture = new();

    [Fact]
    public async Task Settings_are_answered_without_the_secret()
    {
        Assert.Equal("""{"clientId":null,"hasSecret":false,"redirectUri":"https://media.example.org/api/v1/youtube/oauth/callback"}""",
            Json(await CallAsync(YouTubeOperations.GetYouTubeSettings)));

        Assert.Equal("""{"clientId":"client-1","hasSecret":true,"redirectUri":"https://media.example.org/api/v1/youtube/oauth/callback"}""",
            Json(await CallAsync(YouTubeOperations.SetYouTubeSettings, """{"clientId":"client-1","clientSecret":"s3cret"}""")));
    }

    [Fact]
    public async Task Invalid_settings_are_a_problem_with_its_text_arguments()
    {
        var problem = Assert.IsType<AddonProblemResult>(await CallAsync(YouTubeOperations.SetYouTubeSettings, """{"clientId":"a b"}"""));

        Assert.Equal((400, "youtube.settings_invalid", "length"), (problem.StatusCode, problem.Code, problem.Variant));
    }

    [Fact]
    public async Task A_full_store_is_the_problem_of_the_host()
    {
        _fixture.Db.IsFull = true;

        Assert.IsType<AddonStoreLimitResult>(await CallAsync(YouTubeOperations.SetYouTubeSettings, """{"clientId":"client-1"}"""));
    }

    [Fact]
    public async Task The_account_is_answered_with_all_members()
    {
        Assert.Equal("""{"linkAvailable":false,"state":"none","reason":null,"channelTitle":null,"linkedAt":null}""",
            Json(await CallAsync(YouTubeOperations.GetYouTubeAccount)));

        await _fixture.LinkAsync();

        Assert.Equal("""{"linkAvailable":true,"state":"active","reason":null,"channelTitle":"My channel","linkedAt":"2026-12-16T12:00:00+00:00"}""",
            Json(await CallAsync(YouTubeOperations.GetYouTubeAccount)));
    }

    [Fact]
    public async Task Start_callback_and_unlink_work_through_the_operations()
    {
        _fixture.StoreClient();
        using var start = JsonDocument.Parse(Json(await CallAsync(YouTubeOperations.StartYouTubeAccountLink)));
        var query = AccountFixture.Query(start.RootElement.GetProperty("url").GetString()!);

        // The browser comes back without a session.
        var callback = await HandlerOf(YouTubeOperations.YouTubeOAuthCallback)(new FakeLegacyRequest(_fixture, null, null, ("state", query["state"]), ("code", "code-1")));

        Assert.Equal(AccountFixture.RedirectUri, query["redirect_uri"]);
        Assert.Equal("/account/youtube", Assert.IsType<AddonRedirectResult>(callback).Path);
        Assert.Equal(204, Assert.IsType<AddonStatusResult>(await CallAsync(YouTubeOperations.UnlinkYouTubeAccount)).StatusCode);
        var again = Assert.IsType<AddonProblemResult>(await CallAsync(YouTubeOperations.UnlinkYouTubeAccount));
        Assert.Equal((404, "youtube.not_linked"), (again.StatusCode, again.Code));
    }

    [Fact]
    public async Task A_failed_callback_redirects_with_its_code()
    {
        var callback = await HandlerOf(YouTubeOperations.YouTubeOAuthCallback)(new FakeLegacyRequest(_fixture, null, null, ("state", "unknown"), ("code", "code-1")));

        Assert.Equal("/account/youtube?linkError=youtube.oauth_state_invalid", Assert.IsType<AddonRedirectResult>(callback).Path);
    }

    private Task<AddonResult> CallAsync(string operation, string? body = null) => HandlerOf(operation)(new FakeLegacyRequest(_fixture, _fixture.User, body));

    private static Func<AddonLegacyRequest, Task<AddonResult>> HandlerOf(string operation) =>
        (Func<AddonLegacyRequest, Task<AddonResult>>)Assert.Single(RecordingBuilder.Configure(new YouTubeAddon()).Registrations,
            r => r.Method == nameof(IFirstPartyBuilder.HandleLegacy) && (string)r.Arguments[0]! == operation).Arguments[1]!;

    private static string Json(AddonResult result)
    {
        var json = Assert.IsType<AddonJsonResult>(result);
        Assert.Equal(200, json.StatusCode);
        return JsonSerializer.Serialize(json.Value, json.Value.GetType(), JsonSerializerOptions.Web).Replace("\\u002B", "+", StringComparison.Ordinal);
    }
}
