using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Feeds;

namespace Snugshelf.Addons.Abstractions.Tests.Feeds;

/// <summary>The rules and records of feed sources (contract 1.6.0).</summary>
public sealed class FeedContractTests
{
    private static readonly DateTimeOffset Published = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("UC123_abc-x", true)]
    [InlineData("feed:42", true)]
    [InlineData("a.b~c", true)]
    [InlineData("a b", false)]
    [InlineData("a/b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void External_ids_use_the_external_id_alphabet(string? id, bool valid)
    {
        var regex = id is not null && Regex.IsMatch(id, FeedRules.ExternalIdPattern);

        Assert.Equal((valid, valid), (FeedRules.IsValidExternalId(id), regex));
    }

    [Fact]
    public void Widths_end_where_the_columns_end()
    {
        Assert.Equal(
            (true, false, true, false, false, true, false, true, false),
            (FeedRules.IsValidExternalId(new string('e', 200)), FeedRules.IsValidExternalId(new string('e', 201)),
                FeedRules.IsValidTitle(new string('t', 500)), FeedRules.IsValidTitle(new string('t', 501)), FeedRules.IsValidTitle(""),
                FeedRules.IsValidThumbnailUrl(Url(2048)), FeedRules.IsValidThumbnailUrl(Url(2049)),
                FeedRules.IsValidFetchState(State(8000)), FeedRules.IsValidFetchState(State(8001))));
    }

    [Theory]
    [InlineData("https://img.example.org/a.jpg", true)]
    [InlineData("http://192.0.2.30/a.png", true)]
    [InlineData("ftp://img.example.org/a.jpg", false)]
    [InlineData("/relative/a.jpg", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    public void Thumbnail_urls_are_absolute_http_urls(string url, bool valid) =>
        Assert.Equal(valid, FeedRules.IsValidThumbnailUrl(url));

    [Theory]
    [InlineData("{\"cursor\":\"x\"}", true, true)]
    [InlineData("[1,2]", true, false)]
    [InlineData("\"etag\"", true, false)]
    [InlineData("{broken", false, false)]
    [InlineData("", false, false)]
    public void Fetch_states_are_json_and_play_parameters_json_objects(string json, bool state, bool parameters) =>
        Assert.Equal((state, parameters), (FeedRules.IsValidFetchState(json), FeedRules.IsValidPlayParameters(json)));

    [Theory]
    [InlineData("bad-input", true)]
    [InlineData("handle_unknown.2", true)]
    [InlineData("Bad", false)]
    [InlineData("-bad", false)]
    [InlineData("bad input", false)]
    public void Failure_codes_are_lower_case_with_dots_dashes_and_underscores(string code, bool valid) =>
        Assert.Equal((valid, valid), (FeedRules.IsValidFailureCode(code), Regex.IsMatch(code, FeedRules.FailureCodePattern)));

    [Fact]
    public void A_fetch_takes_500_entries_and_refuses_501()
    {
        var full = Result(Enumerable.Range(1, 500).Select(n => Entry("e-" + n)).ToList());
        var over = Result(Enumerable.Range(1, 501).Select(n => Entry("e-" + n)).ToList());

        Assert.Equal(((string?)null, "more than 500 entries"), (FeedRules.Problem(full), FeedRules.Problem(over)));
    }

    [Fact]
    public void A_fetch_refuses_an_entry_id_returned_twice()
    {
        var result = Result([Entry("e-1"), Entry("e-2"), Entry("e-1")]);

        Assert.Equal("entry 'e-1' returned twice", FeedRules.Problem(result));
    }

    [Fact]
    public void A_fetch_refuses_values_outside_the_widths()
    {
        Assert.Equal(
            ("entry external id outside the rule", "entry 'e-1': title empty or longer than 500 characters", "entry 'e-1': thumbnail URL invalid",
                "title empty or longer than 500 characters", "thumbnail URL invalid", "fetch state not JSON or longer than 8000 characters"),
            (FeedRules.Problem(Result([Entry(new string('e', 201))])),
                FeedRules.Problem(Result([Entry("e-1") with { Title = new string('t', 501) }])),
                FeedRules.Problem(Result([Entry("e-1") with { ThumbnailUrl = Url(2049) }])),
                FeedRules.Problem(Result([]) with { Title = "" }),
                FeedRules.Problem(Result([]) with { ThumbnailUrl = "not a url" }),
                FeedRules.Problem(Result([]) with { FetchState = State(8001) })));
    }

    [Fact]
    public void A_fetch_at_every_bound_keeps_the_rules()
    {
        var result = new FeedFetchResult(new string('t', 500), Url(2048), [Entry(new string('e', 200)) with { Title = new string('t', 500), ThumbnailUrl = Url(2048) }],
            State(8000), true);

        Assert.Null(FeedRules.Problem(result));
    }

    [Fact]
    public void Resolutions_carry_their_kind_and_are_checked_by_kind()
    {
        var found = FeedResolution.Found("feed:1", "Cast one", "https://img.example.org/1.jpg");
        var missing = FeedResolution.NotFound();
        var invalid = FeedResolution.Invalid("bad-input");

        Assert.Equal(
            (FeedResolutionStatus.Found, "feed:1", "Cast one", (string?)null, FeedResolutionStatus.NotFound, FeedResolutionStatus.Invalid, "bad-input"),
            (found.Status, found.ExternalId, found.Title, found.Code, missing.Status, invalid.Status, invalid.Code));
        Assert.Equal(
            ((string?)null, (string?)null, (string?)null, "external id outside the rule", "title empty or longer than 500 characters", "thumbnail URL invalid",
                "code outside the rule"),
            (FeedRules.Problem(found), FeedRules.Problem(missing), FeedRules.Problem(invalid), FeedRules.Problem(FeedResolution.Found("a b", "x")),
                FeedRules.Problem(FeedResolution.Found("a", new string('t', 501))), FeedRules.Problem(FeedResolution.Found("a", "x", "ftp://x/y")),
                FeedRules.Problem(FeedResolution.Invalid("Bad Input"))));
        Assert.Throws<ArgumentException>(() => FeedResolution.Invalid(""));
    }

    [Fact]
    public void Play_targets_need_an_engine_and_a_parameter_object()
    {
        Assert.Equal(
            ((string?)null, "engine missing", "parameters not a JSON object"),
            (FeedRules.Problem(new FeedPlayTarget("audio-player", "{\"url\":\"https://media.example.org/1.mp3\"}")),
                FeedRules.Problem(new FeedPlayTarget(" ", "{}")), FeedRules.Problem(new FeedPlayTarget("audio-player", "[]"))));
    }

    private static FeedEntryData Entry(string id) => new(id, "Episode " + id, Published, null);

    private static FeedFetchResult Result(IReadOnlyList<FeedEntryData> entries) => new(null, null, entries, null, false);

    private static string Url(int length)
    {
        const string prefix = "https://img.example.org/";
        return prefix + new string('a', length - prefix.Length);
    }

    private static string State(int length) => "\"" + new string('s', length - 2) + "\"";
}
