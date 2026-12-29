using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api.YouTube;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>
/// The YouTube operations declared for <c>snugshelf.youtube</c>: the check of the old rows after unlink and callback, the
/// answers without the addon, sign-in, and the codes with their texts. Both providers.
/// </summary>
public sealed class YouTubeLegacyTests(PostgresFixture postgres)
{
    private const string Library = "/youtube/libraries/11111111-2222-3333-4444-555555555555";

    private static readonly (HttpMethod Method, string Path)[] Admin = [(HttpMethod.Get, "/youtube/settings"), (HttpMethod.Put, "/youtube/settings")];

    private static readonly (HttpMethod Method, string Path)[] SignedIn =
    [
        (HttpMethod.Get, "/youtube/account"), (HttpMethod.Post, "/youtube/account/link"), (HttpMethod.Delete, "/youtube/account"),
        (HttpMethod.Get, Library), (HttpMethod.Get, Library + "/channels"), (HttpMethod.Put, Library + "/channels/UC1/bell"),
        (HttpMethod.Get, Library + "/channels/UC1/videos"), (HttpMethod.Get, Library + "/videos"), (HttpMethod.Get, Library + "/playlists"),
        (HttpMethod.Get, Library + "/playlists/PL1"), (HttpMethod.Get, Library + "/videos/v1"), (HttpMethod.Get, Library + "/videos/v1/next"),
        (HttpMethod.Put, Library + "/videos/v1/state"),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Notes each call with the store rows the addon had written by then, and throws when told to.</summary>
    private sealed class RecordingCheck(TestDatabase db, bool fail) : IYouTubeOldRowsCheck
    {
        public List<string> Calls { get; } = [];

        public Task CheckUserAsync(Guid userId, CancellationToken cancellationToken) => NoteAsync("user " + userId, cancellationToken);

        public Task CheckAllAsync(CancellationToken cancellationToken) => NoteAsync("all", cancellationToken);

        private async Task NoteAsync(string call, CancellationToken cancellationToken)
        {
            await using var context = db.CreateContexts().CreateDbContext();
            var rows = await context.AddonData.Where(d => d.AddonId == YouTubeOperations.AddonId).Select(d => d.Key).ToListAsync(cancellationToken);
            Calls.Add($"{call} after {string.Join(",", rows)}");
            if (fail)
                throw new InvalidOperationException("the check fails on request");
        }
    }

    private async Task<(ItemHost Host, RecordingCheck Check)> StartAsync(DatabaseKind kind, bool withAddon = true, bool fail = false,
        params (string Key, string? Value)[] settings)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        var check = new RecordingCheck(first.Db, fail);
        var bundle = withAddon ? YouTubeOperations.Bundle(first) : first.Bundle(first.Package());
        return (await first.StartAsync(bundle, s => YouTubeOperations.Declare(s, check), settings), check);
    }

    private static async Task<(HttpStatusCode Status, string? Code, string? Detail)> ProblemAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        return (response.StatusCode, (string?)body["code"], (string?)body["detail"]);
    }

    private static int Warnings(ItemHost host) =>
        host.Host.Logs.Events.Count(e => e.MessageTemplate.Text.Contains("Checking the old YouTube rows failed", StringComparison.Ordinal)
            && e.Level == Serilog.Events.LogEventLevel.Warning && e.Exception is InvalidOperationException { Message: "the check fails on request" });

    [Theory]
    [InlineData(DatabaseKind.Postgres, false)]
    [InlineData(DatabaseKind.Postgres, true)]
    [InlineData(DatabaseKind.Sqlite, false)]
    [InlineData(DatabaseKind.Sqlite, true)]
    public async Task Unlink_answers_as_the_addon_says_and_checks_the_old_rows_of_the_caller_afterwards(DatabaseKind kind, bool fail)
    {
        var (host, check) = await StartAsync(kind, fail: fail);
        await using var _ = host;
        var user = await host.AddUserAsync();

        using var unlinked = await SendAsync(host.Client, HttpMethod.Delete, "/youtube/account", TestAuth.User(user));
        using var busy = await SendAsync(host.Client, HttpMethod.Delete, "/youtube/account?busy=true", TestAuth.User(user), language: "en");

        Assert.Equal((HttpStatusCode.NoContent, ""), (unlinked.StatusCode, await unlinked.Content.ReadAsStringAsync(Ct)));
        Assert.Equal((HttpStatusCode.Conflict, "youtube.busy", "Your YouTube link is being changed right now. Try again in a moment."), await ProblemAsync(busy));
        var call = $"user {user} after {YouTubeCaseAddon.UnlinkRow}";
        Assert.Equal([call, call], check.Calls);
        Assert.Equal(fail ? 2 : 0, Warnings(host));
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, false)]
    [InlineData(DatabaseKind.Postgres, true)]
    [InlineData(DatabaseKind.Sqlite, false)]
    [InlineData(DatabaseKind.Sqlite, true)]
    public async Task The_callback_redirects_as_the_addon_says_and_checks_every_old_row_afterwards(DatabaseKind kind, bool fail)
    {
        var (host, check) = await StartAsync(kind, fail: fail);
        await using var _ = host;

        using var linked = await SendAsync(host.Client, HttpMethod.Get, "/youtube/oauth/callback?state=s&code=c", null);
        using var denied = await SendAsync(host.Client, HttpMethod.Get, "/youtube/oauth/callback?state=s&error=access_denied", null);

        Assert.Equal((HttpStatusCode.Redirect, "/account/youtube"), (linked.StatusCode, linked.Headers.Location?.OriginalString));
        Assert.Equal((HttpStatusCode.Redirect, "/account/youtube?linkError=youtube.oauth_denied"), (denied.StatusCode, denied.Headers.Location?.OriginalString));
        const string call = "all after " + YouTubeCaseAddon.CallbackRow;
        Assert.Equal([call, call], check.Calls);
        Assert.Equal(fail ? 2 : 0, Warnings(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_bell_hands_its_body_to_the_addon_and_the_answer_is_enriched(DatabaseKind kind)
    {
        var (host, check) = await StartAsync(kind);
        await using var _ = host;
        var auth = TestAuth.User(await host.AddUserAsync());
        var catalogue = await RegisterAsync(host.Client, auth, storePolicy: null);
        Task<HttpResponseMessage> BellAsync(string? body, string? hash = null) => SendAsync(host.Client, HttpMethod.Put, Library + "/channels/UC1/bell", auth, hash, "en",
            content: body is null ? null : new StringContent(body, Encoding.UTF8, "application/json"));

        var plain = await JsonAsync(await BellAsync("""{ "on": false }"""));
        var enriched = await JsonAsync(await BellAsync("""{ "on": true }""", catalogue));

        Assert.Equal("""{"channelId":"UC1","title":"Channel","thumbUrl":null,"bell":false}""", plain.ToJsonString());
        Assert.True((bool)enriched["bell"]!);
        Assert.Equal("""{"on":false}""", enriched["view"]!["actions"]!["bellOff"]!["body"]!.ToJsonString());
        Assert.Equal((HttpStatusCode.BadRequest, "youtube.state_invalid", "The app did not say whether to turn the bell on or off. Update the app."),
            await ProblemAsync(await BellAsync(null)));
        Assert.Empty(check.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_the_addon_the_callback_redirects_to_the_account_page_and_every_other_operation_answers_404(DatabaseKind kind)
    {
        var (host, _) = await StartAsync(kind, withAddon: false, settings: ("Http:BaseUrl", "/media"));
        await using var running = host;

        foreach (var (method, path) in Admin.Concat(SignedIn))
        {
            Assert.Equal((HttpStatusCode.NotFound, "addon.not_found", "This addon does not exist or is not loaded. Reload the page."),
                await ProblemAsync(await SendAsync(host.Client, method, path, TestAuth.Admin(host.AdminId), language: "en")));
        }
        using var callback = await SendAsync(host.Client, HttpMethod.Get, "/youtube/oauth/callback?state=s&code=c", null);
        Assert.Equal((HttpStatusCode.Redirect, "/media/account/youtube?linkError=youtube.oauth_failed"), (callback.StatusCode, callback.Headers.Location?.OriginalString));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Only_the_callback_answers_without_a_sign_in_and_the_settings_need_an_admin(DatabaseKind kind)
    {
        var (host, check) = await StartAsync(kind);
        await using var _ = host;
        var user = TestAuth.User(await host.AddUserAsync());

        foreach (var (method, path) in Admin.Concat(SignedIn))
            Assert.Equal((path, HttpStatusCode.Unauthorized), (path, (await SendAsync(host.Client, method, path, null)).StatusCode));
        foreach (var (method, path) in Admin)
            Assert.Equal((path, HttpStatusCode.Forbidden), (path, (await SendAsync(host.Client, method, path, user)).StatusCode));
        Assert.Empty(check.Calls);
    }

    [Fact]
    public void The_codes_and_variants_are_exactly_the_youtube_problem_texts_of_the_server()
    {
        var expected = YouTubeProblemCodes.All.Select(c => "problems." + c).Concat(YouTubeProblemCodes.VariantTextKeys).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(14, YouTubeProblemCodes.All.Count);
        foreach (var (_, texts) in ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly).Texts)
            Assert.Equal(expected, texts.Keys.Where(k => k.StartsWith("problems.youtube.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }
}
