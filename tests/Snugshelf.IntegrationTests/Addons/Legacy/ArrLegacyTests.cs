using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Integrations;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api.Arr;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Tests;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>
/// The *arr operations declared for <c>snugshelf.arr</c>: what reaches the addon, the checks of the webhook the host keeps,
/// the answers without the addon, sign-in, and the codes with their texts. Both providers.
/// </summary>
public sealed class ArrLegacyTests(PostgresFixture postgres)
{
    private const string Id = "11111111-2222-3333-4444-555555555555";
    private const string Instances = "/integrations/arr";
    private const string Download = """{"eventType":"Download","movie":{"folderPath":"/movies/Quiet Orbit"}}""";

    private static readonly (string Operation, HttpMethod Method, string Path, string? Body)[] Admin =
    [
        ("listArrInstances", HttpMethod.Get, Instances, null),
        ("getArrInstance", HttpMethod.Get, $"{Instances}/{Id}", null),
        ("createArrInstance", HttpMethod.Post, Instances, """{"kind":"radarr","name":"Movies","pathMappings":[{"from":"/data","to":"/media"}],"removeEntryAfterDelete":null}"""),
        ("updateArrInstance", HttpMethod.Put, $"{Instances}/{Id}", """{"kind":null,"name":"Shows","baseUrl":"http://sonarr:8989","apiKey":"","pathMappings":null,"removeEntryAfterDelete":true}"""),
        ("deleteArrInstance", HttpMethod.Delete, $"{Instances}/{Id}", null),
        ("testArrInstance", HttpMethod.Post, $"{Instances}/{Id}/test", null),
        ("renewArrWebhookSecret", HttpMethod.Post, $"{Instances}/{Id}/webhook-secret", null),
        ("listArrLibraryCoverage", HttpMethod.Get, Instances + "/libraries", null),
        ("createArrRequestTarget", HttpMethod.Post, $"{Instances}/{Id}/targets", Target("null")),
        ("updateArrRequestTarget", HttpMethod.Put, $"{Instances}/targets/{Id}", Target("7")),
        ("deleteArrRequestTarget", HttpMethod.Delete, $"{Instances}/targets/{Id}", null),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Target(string version) =>
        """{"name":"4K","is4K":true,"isDefault":false,"qualityProfileId":4,"rootFolderPath":"/data/tv","tags":[2,1]"""
        + ""","minimumAvailability":"inCinemas","seriesType":"anime","seasonFolders":true,"animeQualityProfileId":5"""
        + $$""","animeRootFolderPath":"/data/anime","animeTags":[3],"searchOnAdd":false,"version":{{version}},"tagRequestsWithUser":true}""";

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    private async Task<ItemHost> StartAsync(DatabaseKind kind, bool withAddon = true)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        return await first.StartAsync(withAddon ? ArrOperations.Bundle(first) : first.Bundle(first.Package()));
    }

    private static Task<HttpResponseMessage> CallAsync(ItemHost host, (string, HttpMethod Method, string Path, string? Body) call, AuthenticationHeaderValue? auth) =>
        SendAsync(host.Client, call.Method, call.Path, auth, language: "en", content: call.Body is null ? null : Json(call.Body));

    private static async Task<(HttpStatusCode Status, string? Code, string? Detail)> ProblemAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        return (response.StatusCode, (string?)body["code"], (string?)body["detail"]);
    }

    private static async Task<(Guid Id, string Secret)> AddServiceAsync(ItemHost host, string addonId, string kind)
    {
        var secret = ServiceWebhookSecrets.Issue();
        await using var context = await host.ContextAsync();
        var service = new ExternalService
        {
            AddonId = addonId, Kind = kind, Name = kind, BaseUrl = "http://service.test", SecretEncrypted = "x", WebhookSecretHash = secret.Hash,
            Points = "request-backend,media-manager", CreatedAt = DateTimeOffset.UtcNow,
        };
        context.ExternalServices.Add(service);
        await context.SaveChangesAsync(Ct);
        return (service.Id, secret.Plain);
    }

    private static Task<HttpResponseMessage> HookAsync(ItemHost host, Guid instanceId, string? secret, HttpContent payload) =>
        SendAsync(host.Client, HttpMethod.Post, $"/hooks/arr/{instanceId}",
            secret is null ? null : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("any:" + secret))),
            language: "en", content: payload);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_operation_reaches_the_addon_with_its_route_caller_and_body(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);

        foreach (var call in Admin)
        {
            var reached = await JsonAsync(await CallAsync(host, call, TestAuth.Admin(host.AdminId)));

            Assert.Equal((call.Operation, host.AdminId.ToString()), ((string?)reached["operation"], (string?)reached["callerId"]));
            var route = !call.Path.Contains(Id, StringComparison.Ordinal) ? "{}"
                : call.Path.Contains("/targets/", StringComparison.Ordinal) ? $$"""{"targetId":"{{Id}}"}""" : $$"""{"id":"{{Id}}"}""";
            Assert.Equal((call.Operation, route), (call.Operation, reached["route"]!.ToJsonString()));
            Assert.Equal((call.Operation, call.Body), (call.Operation, reached["body"]?.ToJsonString()));
        }
        Assert.Equal(ArrCaseAddon.Operations, new ArrLegacyEndpoints().Operations.Select(o => o.Id));
        Assert.Equal(ArrCaseAddon.Operations, Admin.Select(a => a.Operation).Append("arrWebhook"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refusal_of_the_addon_keeps_the_arr_code_and_the_text_of_the_server(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var path = $"{Instances}/{Id}?pending=2";

        Assert.Equal((HttpStatusCode.Conflict, "arr.unmonitor_pending", "2 titles deleted through this instance still have to be unmonitored there. "
            + "Wait for the next cleanup run or check the connection."),
            await ProblemAsync(await SendAsync(host.Client, HttpMethod.Delete, path, TestAuth.Admin(host.AdminId), language: "en")));
        Assert.Equal((HttpStatusCode.Conflict, "arr.unmonitor_pending", "2 \u00fcber diese Instanz gel\u00f6schte Titel m\u00fcssen dort noch aus der "
            + "\u00dcberwachung genommen werden. Warte auf den n\u00e4chsten Lauf der L\u00f6schregeln oder pr\u00fcf die Verbindung."),
            await ProblemAsync(await SendAsync(host.Client, HttpMethod.Delete, path, TestAuth.Admin(host.AdminId), language: "de")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_webhook_hands_the_parsed_payload_to_the_addon_without_a_caller(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var (id, secret) = await AddServiceAsync(host, "snugshelf.arr", "radarr");

        var reached = await JsonAsync(await HookAsync(host, id, secret, Json(Download)));
        var marked = await JsonAsync(await HookAsync(host, id, secret, new ByteArrayContent([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Download)])));
        var nothing = await JsonAsync(await HookAsync(host, id, secret, Json("null")));

        Assert.Equal($$"""{"operation":"arrWebhook","route":{"instanceId":"{{id}}"},"callerId":null,"body":{{Download}}}""", reached.ToJsonString());
        Assert.Equal(Download, marked["body"]!.ToJsonString());
        Assert.Null(nothing["body"]);
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, true)]
    [InlineData(DatabaseKind.Postgres, false)]
    [InlineData(DatabaseKind.Sqlite, true)]
    [InlineData(DatabaseKind.Sqlite, false)]
    public async Task The_webhook_checks_secret_size_and_json_before_the_addon_also_without_it(DatabaseKind kind, bool withAddon)
    {
        await using var host = await StartAsync(kind, withAddon);
        var (id, secret) = await AddServiceAsync(host, "snugshelf.arr", "sonarr");
        var (foreign, foreignSecret) = await AddServiceAsync(host, "org.example.other", "sonarr");
        var refused = (HttpStatusCode.Unauthorized, "arr.webhook_unauthorized",
            "The webhook password is missing or wrong. Enter the current webhook secret in the webhook connection.");
        async Task RefusedAsync(Guid instanceId, string? presented)
        {
            using var response = await HookAsync(host, instanceId, presented, Json(Download));
            Assert.Equal("Basic realm=\"snugshelf\", charset=\"UTF-8\"", response.Headers.WwwAuthenticate.ToString());
            Assert.Equal(refused, await ProblemAsync(response));
        }

        await RefusedAsync(id, null);
        await RefusedAsync(id, "wrong");
        await RefusedAsync(foreign, foreignSecret);

        Assert.Equal((HttpStatusCode.BadRequest, "arr.webhook_payload_invalid", "The webhook sent data that is not JSON. Check the webhook connection of the instance."),
            await ProblemAsync(await HookAsync(host, id, secret, Json("{ nope"))));
        var limit = ArrLegacyEndpoints.MaxWebhookBytes;
        var tooLarge = (HttpStatusCode.BadRequest, "arr.webhook_payload_invalid", "The webhook sent more than 1 MB. Check the webhook connection of the instance.");
        Assert.Equal(tooLarge, await ProblemAsync(await HookAsync(host, id, secret, Json(Padded(limit + 1)))));
        Assert.Equal(tooLarge, await ProblemAsync(await HookAsync(host, id, secret, new UnknownLength(Padded(limit + 1)))));

        using var accepted = await HookAsync(host, id, secret, Json(Padded(limit)));
        if (withAddon)
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        else
            Assert.Equal((HttpStatusCode.NotFound, "addon.not_found", "This addon does not exist or is not loaded. Reload the page."), await ProblemAsync(accepted));

        // The accepted calls above reset the counter: three attempts are free again, the fourth starts the delay.
        await RefusedAsync(Guid.CreateVersion7(), secret);
        for (var i = 0; i < 3; i++)
            await RefusedAsync(id, "wrong");
        using var throttled = await HookAsync(host, id, secret, Json(Download));
        Assert.Equal((HttpStatusCode.TooManyRequests, "auth.too_many_attempts"), (throttled.StatusCode, (await ProblemAsync(throttled)).Code));

        static string Padded(int length) => "{}" + new string(' ', length - 2);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_the_addon_every_operation_answers_404(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, withAddon: false);

        foreach (var call in Admin)
        {
            Assert.Equal((HttpStatusCode.NotFound, "addon.not_found", "This addon does not exist or is not loaded. Reload the page."),
                await ProblemAsync(await CallAsync(host, call, TestAuth.Admin(host.AdminId))));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_operation_but_the_webhook_needs_an_admin(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var user = TestAuth.User(await host.AddUserAsync());

        foreach (var call in Admin)
        {
            Assert.Equal((call.Operation, HttpStatusCode.Unauthorized), (call.Operation, (await CallAsync(host, call, null)).StatusCode));
            Assert.Equal((call.Operation, HttpStatusCode.Forbidden), (call.Operation, (await CallAsync(host, call, user)).StatusCode));
        }
    }

    [Fact]
    public void The_codes_and_variants_are_exactly_the_arr_problem_texts_of_the_server()
    {
        var expected = ArrProblemCodes.All.Select(c => "problems." + c).Concat(ArrProblemCodes.VariantTextKeys).Order(StringComparer.Ordinal).ToList();

        Assert.Equal((22, 16), (ArrProblemCodes.All.Count, ArrProblemCodes.VariantTextKeys.Count));
        foreach (var (_, texts) in ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly).Texts)
        {
            Assert.Equal(expected, texts.Keys.Where(k => k.StartsWith("problems.arr.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        }
    }

    /// <summary>A body without <c>Content-Length</c>, so only the bytes read tell its size.</summary>
    private sealed class UnknownLength(string text) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(Encoding.UTF8.GetBytes(text), Ct).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
