using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.Server.Tests.Views.Catalogue;

/// <summary>Reading, checking and normalizing a <c>registerCatalogue</c> body (VIEWS.md 3, 6.1, 6.2).</summary>
public sealed class ClientCatalogueReaderTests
{
    private static readonly IViewFormats FormatOne = new ViewFormats();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A valid catalogue: every mandatory primitive in version 1 plus <paramref name="extraBlocks"/>.</summary>
    private static JsonObject Catalogue(int extraBlocks = 0, int engines = 0, string platform = "tvos", int[]? formats = null, bool primitives = true)
    {
        var blocks = new JsonArray();
        if (primitives)
        {
            foreach (var type in MandatoryPrimitives.Types)
                blocks.Add(new JsonObject { ["type"] = type, ["v"] = new JsonArray(1) });
        }
        for (var i = 0; i < extraBlocks; i++)
            blocks.Add(new JsonObject { ["type"] = $"extra{i}", ["v"] = new JsonArray(1) });
        var engineArray = new JsonArray();
        for (var i = 0; i < engines; i++)
            engineArray.Add(new JsonObject { ["type"] = $"engine{i}", ["v"] = 1 });
        return new JsonObject
        {
            ["client"] = new JsonObject { ["name"] = "snugshelf-apple", ["version"] = "1.0.0", ["platform"] = platform },
            ["formats"] = new JsonArray([.. (formats ?? [1]).Select(f => (JsonNode)f)]),
            ["blocks"] = blocks,
            ["engines"] = engineArray,
            ["icons"] = new JsonArray("play", "search"),
            ["capabilities"] = new JsonObject
            {
                ["input"] = new JsonArray("focus"),
                ["webEngine"] = false,
                ["admin"] = false,
                ["storePolicy"] = "apple",
                ["languages"] = new JsonArray("de", "en"),
            },
        };
    }

    private static ClientCatalogueReadResult Read(JsonNode body, IViewFormats? formats = null) =>
        ClientCatalogueReader.Read(Encoding.UTF8.GetBytes(body.ToJsonString()), formats ?? FormatOne);

    private static ClientCatalogueReadResult.Accepted Accepted(ClientCatalogueReadResult result) =>
        Assert.IsType<ClientCatalogueReadResult.Accepted>(result);

    private static string InvalidDetail(ClientCatalogueReadResult result) => Assert.IsType<ClientCatalogueReadResult.Invalid>(result).Detail;

    /// <summary><paramref name="body"/> padded with trailing spaces to exactly <paramref name="bytes"/> bytes.</summary>
    private static byte[] Padded(JsonNode body, int bytes)
    {
        var json = Encoding.UTF8.GetBytes(body.ToJsonString());
        Assert.True(json.Length <= bytes);
        return [.. json, .. Enumerable.Repeat((byte)' ', bytes - json.Length)];
    }

    [Fact]
    public void A_reordered_document_with_duplicates_has_the_same_normal_form_and_hash()
    {
        var ordered = Catalogue();
        var shuffled = Catalogue();
        var blocks = shuffled["blocks"]!.AsArray();
        var reversed = blocks.Select(b => b!.DeepClone()).Reverse().ToList();
        blocks.Clear();
        foreach (var block in reversed)
            blocks.Add(block);
        blocks.Add(new JsonObject { ["type"] = "stack", ["v"] = new JsonArray(1, 1) });
        shuffled["icons"] = new JsonArray("search", "play", "search");
        shuffled["formats"] = new JsonArray(1, 1);
        shuffled["capabilities"]!["languages"] = new JsonArray("en", "de", "en");

        var first = Accepted(Read(ordered));
        var second = Accepted(Read(shuffled));

        Assert.Equal(first.Json, second.Json);
        Assert.Equal(first.Hash, second.Hash);
    }

    [Fact]
    public void Normalization_merges_versions_and_features_and_sorts_every_list()
    {
        var body = Catalogue();
        body["blocks"]!.AsArray().Add(new JsonObject { ["type"] = "hubRow", ["v"] = new JsonArray(3, 1) });
        body["blocks"]!.AsArray().Add(new JsonObject { ["type"] = "hubRow", ["v"] = new JsonArray(2) });
        body["engines"] = new JsonArray(
            new JsonObject { ["type"] = "video-player", ["v"] = 2, ["features"] = new JsonArray("trickplay") },
            new JsonObject { ["type"] = "video-player", ["v"] = 1, ["features"] = new JsonArray("libass", "hls") },
            new JsonObject { ["type"] = "video-player", ["v"] = 1, ["features"] = new JsonArray("hls", "direct") },
            new JsonObject { ["type"] = "live-player", ["v"] = 1 });
        body["formats"] = new JsonArray(3, 1, 3);
        body["capabilities"]!["input"] = new JsonArray("touch", "focus", "touch");

        var catalogue = Accepted(Read(body)).Catalogue;

        Assert.Equal([1, 2, 3], catalogue.Blocks.Single(b => b.Type == "hubRow").V);
        Assert.Equal(catalogue.Blocks.Select(b => b.Type).Order(StringComparer.Ordinal), catalogue.Blocks.Select(b => b.Type));
        Assert.Equal(
            ["live-player:1:", "video-player:1:direct,hls,libass", "video-player:2:trickplay"],
            catalogue.Engines.Select(e => $"{e.Type}:{e.V}:{string.Join(',', e.Features)}"));
        Assert.Equal([1, 3], catalogue.Formats);
        Assert.Equal(["focus", "touch"], catalogue.Capabilities.Input);
    }

    [Fact]
    public void The_canonical_json_has_no_whitespace_and_the_hash_is_its_lowercase_sha256()
    {
        var body = JsonNode.Parse("""
            {
              "client": { "name": "web", "version": "2", "platform": "web" },
              "formats": [1],
              "blocks": [ { "type": "text", "v": [1] } ],
              "capabilities": { "input": ["pointer"] }
            }
            """)!;
        var catalogue = ClientCatalogueNormalizer.Normalize(new ClientCatalogueDocument(
            new ClientCatalogueClient("web", "2", "web"), [1], [new ClientCatalogueBlock("text", [1])], [], [],
            new ClientCatalogueCapabilities(["pointer"], false, false, null, [])));

        var json = ClientCatalogueNormalizer.ToJson(catalogue);

        Assert.Equal(
            """{"client":{"name":"web","version":"2","platform":"web"},"formats":[1],"blocks":[{"type":"text","v":[1]}],"engines":[],"icons":[],"capabilities":{"input":["pointer"],"webEngine":false,"admin":false,"storePolicy":null,"languages":[]}}""",
            json);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))), ClientCatalogueNormalizer.Hash(json));
        Assert.Matches("^[0-9a-f]{64}$", ClientCatalogueNormalizer.Hash(json));
        Assert.Equal(json, ClientCatalogueNormalizer.ToJson(ClientCatalogueNormalizer.FromJson(json)));
        Assert.Equal(MandatoryPrimitives.Types.Where(t => t != "text"), Assert.IsType<ClientCatalogueReadResult.PrimitivesMissing>(Read(body)).Missing);
    }

    [Fact]
    public void Optional_lists_and_flags_default_to_empty_and_false()
    {
        var body = Catalogue();
        body.Remove("engines");
        body.Remove("icons");
        body["capabilities"] = new JsonObject { ["input"] = new JsonArray() };

        var catalogue = Accepted(Read(body)).Catalogue;

        Assert.Equal((0, 0, false, false, (string?)null, 0),
            (catalogue.Engines.Count, catalogue.Icons.Count, catalogue.Capabilities.WebEngine, catalogue.Capabilities.Admin,
                catalogue.Capabilities.StorePolicy, catalogue.Capabilities.Languages.Count));
    }

    [Fact]
    public async Task Exactly_64_KiB_of_raw_bytes_are_accepted_and_one_byte_more_is_refused()
    {
        using var fits = new MemoryStream(Padded(Catalogue(), ClientCatalogueReader.MaxBytes));
        using var over = new MemoryStream(Padded(Catalogue(), ClientCatalogueReader.MaxBytes + 1));

        Assert.IsType<ClientCatalogueReadResult.Accepted>(await ClientCatalogueReader.ReadAsync(fits, FormatOne, Ct));
        Assert.Contains("65536 bytes", InvalidDetail(await ClientCatalogueReader.ReadAsync(over, FormatOne, Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public void Five_hundred_blocks_and_fifty_engines_are_accepted_one_more_each_is_refused()
    {
        var extra = ClientCatalogueReader.MaxBlocks - MandatoryPrimitives.Types.Count;

        Assert.IsType<ClientCatalogueReadResult.Accepted>(Read(Catalogue(extraBlocks: extra, engines: ClientCatalogueReader.MaxEngines)));
        Assert.Equal("At most 500 block entries.", InvalidDetail(Read(Catalogue(extraBlocks: extra + 1))));
        Assert.Equal("At most 50 engine entries.", InvalidDetail(Read(Catalogue(engines: ClientCatalogueReader.MaxEngines + 1))));
    }

    [Fact]
    public void Duplicate_entries_count_towards_the_block_limit_before_they_are_merged()
    {
        var body = Catalogue();
        var blocks = body["blocks"]!.AsArray();
        while (blocks.Count <= ClientCatalogueReader.MaxBlocks)
            blocks.Add(new JsonObject { ["type"] = "stack", ["v"] = new JsonArray(1) });

        Assert.Equal("At most 500 block entries.", InvalidDetail(Read(body)));
    }

    [Fact]
    public void Size_is_checked_before_the_primitives()
    {
        var body = Catalogue(primitives: false);
        body["icons"] = new JsonArray([.. Enumerable.Range(0, 7000).Select(i => (JsonNode)$"icon{i}")]);

        Assert.Contains("bytes", InvalidDetail(Read(body)), StringComparison.Ordinal);
    }

    [Fact]
    public void Entry_counts_and_closed_values_are_checked_before_the_format()
    {
        var noFormat = new ViewFormats([2]);

        Assert.Equal("At most 500 block entries.", InvalidDetail(Read(Catalogue(extraBlocks: ClientCatalogueReader.MaxBlocks), noFormat)));
        Assert.StartsWith("client.platform", InvalidDetail(Read(Catalogue(platform: "windows"), noFormat)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_format_is_checked_before_the_primitives_and_names_the_minimum_client_version()
    {
        var formats = new ViewFormats([2], new Dictionary<string, string> { ["tvos"] = "2.0.0" });

        var refused = Assert.IsType<ClientCatalogueReadResult.FormatUnsupported>(Read(Catalogue(primitives: false), formats));
        var otherPlatform = Assert.IsType<ClientCatalogueReadResult.FormatUnsupported>(Read(Catalogue(platform: "ios"), formats));

        Assert.Equal("2.0.0", refused.MinClientVersion);
        Assert.Null(otherPlatform.MinClientVersion);
    }

    [Fact]
    public void A_catalogue_with_a_served_and_an_unserved_format_is_accepted()
    {
        Assert.Equal([1, 2], Accepted(Read(Catalogue(formats: [2, 1]))).Catalogue.Formats);
        Assert.Equal(2, new ViewFormats([1, 2]).Choose([1, 2, 3]));
        Assert.Null(new ViewFormats([1]).Choose([2, 3]));
    }

    [Fact]
    public void Missing_primitives_are_named_in_table_order_and_a_primitive_only_in_version_2_counts_as_missing()
    {
        var body = Catalogue();
        var blocks = body["blocks"]!.AsArray();
        foreach (var block in blocks.Where(b => (string?)b!["type"] is "handoff" or "text").ToList())
            blocks.Remove(block);
        blocks.Add(new JsonObject { ["type"] = "text", ["v"] = new JsonArray(2) });

        Assert.Equal(["text", "handoff"], Assert.IsType<ClientCatalogueReadResult.PrimitivesMissing>(Read(body)).Missing);
    }

    [Theory]
    [InlineData("""{"client":""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"formats":[1],"blocks":[],"capabilities":{"input":[]}}""")]
    public void Malformed_or_incomplete_json_is_refused(string json)
    {
        Assert.IsType<ClientCatalogueReadResult.Invalid>(ClientCatalogueReader.Read(Encoding.UTF8.GetBytes(json), FormatOne));
    }

    [Theory]
    [InlineData("input")]
    [InlineData("storePolicy")]
    [InlineData("blockVersionZero")]
    [InlineData("blockWithoutVersions")]
    [InlineData("engineVersionZero")]
    [InlineData("iconWithSpace")]
    [InlineData("emptyClientName")]
    [InlineData("missingCapabilities")]
    [InlineData("formatZero")]
    public void Invalid_values_are_refused_with_request_invalid(string change)
    {
        var body = Catalogue();
        switch (change)
        {
            case "input":
                body["capabilities"]!["input"] = new JsonArray("focus", "voice");
                break;
            case "storePolicy":
                body["capabilities"]!["storePolicy"] = "google";
                break;
            case "blockVersionZero":
                body["blocks"]!.AsArray().Add(new JsonObject { ["type"] = "hubRow", ["v"] = new JsonArray(0) });
                break;
            case "blockWithoutVersions":
                body["blocks"]!.AsArray().Add(new JsonObject { ["type"] = "hubRow", ["v"] = new JsonArray() });
                break;
            case "engineVersionZero":
                body["engines"] = new JsonArray(new JsonObject { ["type"] = "video-player", ["v"] = 0 });
                break;
            case "iconWithSpace":
                body["icons"] = new JsonArray("play now");
                break;
            case "emptyClientName":
                body["client"]!["name"] = " ";
                break;
            case "missingCapabilities":
                body.Remove("capabilities");
                break;
            case "formatZero":
                body["formats"] = new JsonArray(0, 1);
                break;
        }

        Assert.IsType<ClientCatalogueReadResult.Invalid>(Read(body));
    }

    [Theory]
    [InlineData("a3f1", false)]
    [InlineData("A3F10000000000000000000000000000000000000000000000000000000000AB", false)]
    [InlineData("a3f10000000000000000000000000000000000000000000000000000000000ab", true)]
    [InlineData("g3f10000000000000000000000000000000000000000000000000000000000ab", false)]
    [InlineData(null, false)]
    public void Only_64_lowercase_hex_digits_have_the_shape_of_a_hash(string? value, bool expected)
    {
        Assert.Equal(expected, ClientCatalogueNormalizer.IsHash(value));
    }

    [Fact]
    public void The_mandatory_primitives_are_the_table_of_views_section_6_6()
    {
        Assert.Equal(
            ["stack", "scroll", "text", "image", "icon", "button", "list", "grid", "spacer", "divider", "badge", "progress",
                "textField", "toggle", "select", "multiSelect", "form", "handoff"],
            MandatoryPrimitives.Types);
    }
}
