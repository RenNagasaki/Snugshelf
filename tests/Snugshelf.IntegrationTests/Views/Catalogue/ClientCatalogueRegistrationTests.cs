using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Catalogue;
using static Snugshelf.IntegrationTests.Views.Catalogue.CatalogueSamples;

namespace Snugshelf.IntegrationTests.Views.Catalogue;

/// <summary><c>registerCatalogue</c> over HTTP (VIEWS.md 3, 6.2, 7.1): storage once per hash, refusals and their order. Both providers.</summary>
public sealed class ClientCatalogueRegistrationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(ItemHost host, HttpRequestMessage request)
    {
        using (request)
        {
            using var response = await host.Client.SendAsync(request, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> RegisterAsync(ItemHost host, byte[] body, Guid user) =>
        await SendAsync(host, Register(body, TestAuth.User(user)));

    private static async Task<int> RowsAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.ClientCatalogues.CountAsync(Ct);
    }

    private static string Code(JsonElement body) => body.GetProperty("code").GetString()!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_catalogue_answers_201_and_a_reordered_equivalent_one_200_with_the_same_hash(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var expected = Accepted(Sample());

        var first = await RegisterAsync(host, Bytes(Sample()), user);
        var second = await RegisterAsync(host, Bytes(Sample(reversed: true)), user);

        Assert.Equal((HttpStatusCode.Created, expected.Hash), (first.Status, first.Body.GetProperty("hash").GetString()));
        Assert.Equal((HttpStatusCode.OK, expected.Hash), (second.Status, second.Body.GetProperty("hash").GetString()));
        await using var db = await host.ContextAsync();
        var row = await db.ClientCatalogues.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((expected.Hash, expected.Json), (row.Hash, row.Document));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refusals_answer_with_their_code_in_the_check_order_and_store_nothing(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var oversizeWithoutPrimitives = Sample(primitives: false);
        oversizeWithoutPrimitives["icons"] = new JsonArray([.. Enumerable.Range(0, 7000).Select(i => (JsonNode)$"icon{i}")]);
        var withoutText = Sample();
        withoutText["blocks"]!.AsArray().RemoveAt(MandatoryPrimitives.Types.ToList().IndexOf("text"));

        var oversize = await RegisterAsync(host, Bytes(oversizeWithoutPrimitives), user);
        var overByOne = await RegisterAsync(host, Padded(Sample(), ClientCatalogueReader.MaxBytes + 1), user);
        var blocks = await RegisterAsync(host, Bytes(Sample(extraBlocks: ClientCatalogueReader.MaxBlocks - MandatoryPrimitives.Types.Count + 1)), user);
        var engines = await RegisterAsync(host, Bytes(Sample(engines: ClientCatalogueReader.MaxEngines + 1)), user);
        var platform = await RegisterAsync(host, Bytes(Sample(platform: "windows", primitives: false)), user);
        var primitives = await RegisterAsync(host, Bytes(withoutText), user);

        foreach (var refused in new[] { oversize, overByOne, blocks, engines, platform })
            Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (refused.Status, Code(refused.Body)));
        Assert.Equal((HttpStatusCode.BadRequest, ClientCatalogueProblems.PrimitivesMissing), (primitives.Status, Code(primitives.Body)));
        Assert.Equal(["text"], primitives.Body.GetProperty("errors").GetProperty("blocks").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(0, await RowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_limits_themselves_are_accepted(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        var exactSize = await RegisterAsync(host, Padded(Sample(), ClientCatalogueReader.MaxBytes), user);
        var maxEntries = await RegisterAsync(host,
            Bytes(Sample(extraBlocks: ClientCatalogueReader.MaxBlocks - MandatoryPrimitives.Types.Count, engines: ClientCatalogueReader.MaxEngines)), user);

        Assert.Equal(HttpStatusCode.Created, exactSize.Status);
        Assert.Equal(HttpStatusCode.Created, maxEntries.Status);
        Assert.Equal(2, await RowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_served_format_registration_answers_406_with_the_minimum_client_version_and_system_info_lists_the_served_ones(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres,
            s => s.AddSingleton<IViewFormats>(new ViewFormats([2], new Dictionary<string, string> { ["tvos"] = "2.0.0" })));
        var user = await host.AddUserAsync();

        var refused = await RegisterAsync(host, Bytes(Sample(primitives: false)), user);
        using var info = JsonDocument.Parse(await host.Client.GetStringAsync(new Uri("/api/v1/system/info", UriKind.Relative), Ct));

        Assert.Equal((HttpStatusCode.NotAcceptable, ClientCatalogueProblems.FormatUnsupported, "2.0.0"),
            (refused.Status, Code(refused.Body), refused.Body.GetProperty("minClientVersion").GetString()));
        Assert.Equal([2], info.RootElement.GetProperty("viewFormats").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(0, await RowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Api_keys_may_register_anonymous_callers_may_not_and_a_catalogue_header_is_ignored(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var unknownHash = new string('a', 64);
        var withApiKey = Sample();
        withApiKey["icons"] = new JsonArray("play");

        var anonymous = await SendAsync(host, Register(Bytes(Sample()), auth: null));
        var unknownHeader = await SendAsync(host, Register(Bytes(Sample()), TestAuth.User(user), unknownHash));
        var apiKey = await SendAsync(host, Register(Bytes(withApiKey), TestAuth.ApiKey(user), "not-a-hash"));

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.Status);
        Assert.Equal((HttpStatusCode.Created, Accepted(Sample()).Hash), (unknownHeader.Status, unknownHeader.Body.GetProperty("hash").GetString()));
        Assert.Equal(HttpStatusCode.Created, apiKey.Status);
        Assert.Equal(2, await RowsAsync(host));
    }
}
