using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Abstractions.Tests.Services;

/// <summary>The name rules, records and default members of request backends and media managers (contract 1.5.0).</summary>
public sealed class ServiceContractTests
{
    private static readonly ServiceRecord Service = new(
        Guid.Parse("7d4f2b8e-0000-4000-8000-000000000001"), "shop", "Shop", "http://192.0.2.10:8080", "{}", [ServiceRules.RequestBackend], true, false, 1);

    [Theory]
    [InlineData("shop", true)]
    [InlineData("0shop", true)]
    [InlineData("my-shop", true)]
    [InlineData("Sonarr", false)]
    [InlineData("-a", false)]
    [InlineData("a b", false)]
    [InlineData("a.b", false)]
    [InlineData("a_b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Kinds_and_action_kinds_are_lower_case_names_with_dashes(string? kind, bool valid)
    {
        var regex = kind is not null && Regex.IsMatch(kind, ServiceRules.KindPattern);

        Assert.Equal((valid, valid, valid), (ServiceRules.IsValidKind(kind), ServiceRules.IsValidActionKind(kind), regex));
    }

    [Fact]
    public void Kinds_end_at_32_characters_and_keys_at_200()
    {
        var kind = "a" + new string('b', 31);
        var key = new string('k', 200);

        Assert.Equal(
            (true, false, true, false, true, false),
            (ServiceRules.IsValidKind(kind), ServiceRules.IsValidKind(kind + "b"), ServiceRules.IsValidActionKind(kind), ServiceRules.IsValidActionKind(kind + "b"),
                ServiceRules.IsValidKey(key), ServiceRules.IsValidKey(key + "k")));
    }

    [Theory]
    [InlineData("42", true)]
    [InlineData("b-1", true)]
    [InlineData("Movie.File~2:a_b", true)]
    [InlineData("a b", false)]
    [InlineData("a/b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Keys_are_opaque_strings_of_the_external_id_alphabet(string? key, bool valid)
    {
        var regex = key is not null && Regex.IsMatch(key, ServiceRules.KeyPattern);

        Assert.Equal((valid, valid), (ServiceRules.IsValidKey(key), regex));
    }

    [Theory]
    [InlineData("shop_down", true)]
    [InlineData("no.target-2", true)]
    [InlineData("Shop_down", false)]
    [InlineData("_down", false)]
    [InlineData("shop down", false)]
    [InlineData("", false)]
    public void Failure_codes_are_lower_case_with_dots_dashes_and_underscores(string code, bool valid) =>
        Assert.Equal((valid, valid), (ServiceRules.IsValidFailureCode(code), Regex.IsMatch(code, ServiceRules.FailureCodePattern)));

    [Fact]
    public void Failure_codes_end_at_64_characters()
    {
        var code = "a" + new string('b', 63);

        Assert.Equal((true, false), (ServiceRules.IsValidFailureCode(code), ServiceRules.IsValidFailureCode(code + "b")));
    }

    [Fact]
    public void Value_sets_hold_the_stored_strings_and_content_kinds_equal_the_catalogue_ones()
    {
        Assert.Equal(
            ("movie", "series", "standard", "uhd", "request-backend", "media-manager", CatalogueContentKinds.Movie, CatalogueContentKinds.Series),
            (ServiceRules.Movie, ServiceRules.Series, ServiceRules.Standard, ServiceRules.Uhd, ServiceRules.RequestBackend, ServiceRules.MediaManager,
                ServiceRules.Movie, ServiceRules.Series));
        Assert.Equal(
            (true, false, true, false, true, false),
            (ServiceRules.IsContentKind("series"), ServiceRules.IsContentKind("show"), ServiceRules.IsQuality("uhd"), ServiceRules.IsQuality("4k"),
                ServiceRules.IsPoint("media-manager"), ServiceRules.IsPoint("manager")));
    }

    [Fact]
    public async Task A_request_backend_with_only_the_required_members_has_the_documented_defaults()
    {
        IRequestBackend backend = new MinimalBackend();

        var options = await backend.GetAdvancedOptionsAsync(Service, ServiceRules.Movie, TestContext.Current.CancellationToken);
        await backend.HandleWebhookAsync(Service, new ServiceWebhook(Encoding.UTF8.GetBytes("{}"), "application/json"), TestContext.Current.CancellationToken);

        Assert.Equal((false, (RequestCallResult<RequestAdvancedOptions>?)null), (backend.SupportsAdvancedOptions, options));
    }

    [Fact]
    public void The_default_activity_needs_a_service_with_a_target()
    {
        IRequestBackend backend = new MinimalBackend();
        var empty = new RequestServiceState(Service, new Dictionary<string, int> { [ServiceRules.Movie] = 0 });
        var withTarget = new RequestServiceState(Service with { Id = Guid.NewGuid() }, new Dictionary<string, int> { [ServiceRules.Series] = 1 });

        Assert.Equal((false, false, true), (backend.IsActive([]), backend.IsActive([empty]), backend.IsActive([empty, withTarget])));
    }

    [Theory]
    [InlineData("{\"a\":1,\"b\":[1,2]}", "{ \"b\": [1, 2], \"a\": 1 }", false)]
    [InlineData("{\"a\":1}", "{\"a\":2}", true)]
    [InlineData("{\"b\":[1,2]}", "{\"b\":[2,1]}", true)]
    [InlineData("{}", "{\"a\":null}", true)]
    [InlineData("not json", "not json", false)]
    [InlineData("not json", "{}", true)]
    public void The_default_ownership_change_compares_parsed_settings(string oldJson, string newJson, bool changed)
    {
        IMediaManager manager = new MinimalManager();

        Assert.Equal(changed, manager.IsOwnershipChange(oldJson, newJson));
    }

    [Fact]
    public async Task A_media_manager_without_optional_members_reports_no_dates_added()
    {
        IMediaManager manager = new MinimalManager();

        var dates = await manager.GetDateAddedAsync([Service], ServiceRules.Movie, ["/media/movies"], TestContext.Current.CancellationToken);
        await manager.HandleWebhookAsync(Service, new ServiceWebhook(ReadOnlyMemory<byte>.Empty, null), TestContext.Current.CancellationToken);

        Assert.Null(dates);
    }

    [Theory]
    [InlineData("Movie", true)]
    [InlineData("Episode2", true)]
    [InlineData("A1234567890123456789012345678901", true)]
    [InlineData("A12345678901234567890123456789012", false)]
    [InlineData("", false)]
    [InlineData("1Movie", false)]
    [InlineData("un monitor", false)]
    [InlineData("movie-file", false)]
    public void Audit_detail_names_are_ascii_words_of_up_to_32_characters(string name, bool valid)
    {
        Assert.Equal(valid, ServiceRules.IsValidAuditDetailName(name));
        Assert.Equal(valid, Regex.IsMatch(name, ServiceRules.AuditDetailNamePattern));
    }

    [Fact]
    public void Entry_queries_with_the_same_seasons_in_any_order_are_equal()
    {
        var first = RequestEntryQuery.Of("42", "series", [3, 1, 2]);
        var second = RequestEntryQuery.Of("42", "series", [1, 2, 3]);
        var movie = RequestEntryQuery.Of("7", "movie", null);

        Assert.Equal(first, second);
        Assert.Equal("1,2,3", first.SeasonsKey);
        Assert.Equal([1, 2, 3], first.Seasons);
        Assert.NotEqual(first, RequestEntryQuery.Of("42", "series", [1, 2]));
        Assert.Null(movie.SeasonsKey);
        Assert.Null(movie.Seasons);
    }

    [Fact]
    public void Results_carry_either_a_value_or_a_code()
    {
        var sent = RequestSendOutcome.Sent("b-1");
        var failed = RequestSendOutcome.Failed("shop_down", "The shop is closed.");
        var valid = RequestValidation.Valid("{\"shelf\":\"a\"}");
        var invalid = RequestValidation.Invalid("shelf_missing");
        var ok = ManagerCallResult<bool>.Ok(true);
        var gone = ManagerCallResult<bool>.EntryNotFound();
        var down = ManagerCallResult<bool>.Unavailable("vault.down");

        Assert.Equal((true, "b-1", (string?)null, false, (string?)null, "shop_down"), (sent.Success, sent.EntryKey, sent.Code, failed.Success, failed.EntryKey, failed.Code));
        Assert.Equal((true, "{\"shelf\":\"a\"}", false, (string?)null, "shelf_missing"), (valid.IsValid, valid.NormalizedJson, invalid.IsValid, invalid.NormalizedJson, invalid.Code));
        Assert.Equal(
            (ManagerCallStatus.Ok, true, true, ManagerCallStatus.EntryNotFound, false, ManagerCallStatus.Unavailable, "vault.down"),
            (ok.Status, ok.IsOk, ok.Value, gone.Status, gone.IsOk, down.Status, down.Code));
        Assert.Throws<ArgumentException>(() => RequestSendOutcome.Failed("", "x"));
        Assert.Throws<ArgumentException>(() => ManagerCallResult<bool>.Unavailable(" "));
        Assert.Throws<ArgumentException>(() => OwnershipResult.Owned(Service.Id, ""));
    }

    [Fact]
    public void Scopes_name_their_level_and_numbers()
    {
        Assert.Equal(
            (("entry", (int?)null, (int?)null), ("season", (int?)2, (int?)null), ("episode", (int?)2, (int?)5)),
            (Of(ManagerScope.Entry), Of(ManagerScope.Season(2)), Of(ManagerScope.Episode(2, 5))));
        Assert.Equal((true, false), (ManagerScopeLevels.IsKnown("season"), ManagerScopeLevels.IsKnown("version")));

        static (string, int?, int?) Of(ManagerScope scope) => (scope.Level, scope.SeasonNumber, scope.EpisodeNumber);
    }

    [Fact]
    public void An_addon_of_contract_1_4_that_implements_neither_point_configures_without_them()
    {
        var builder = RecordingBuilder.Create();

        new OldAddon().Configure(builder);
        new NewAddon().Configure(builder);

        Assert.Equal(
            ["AddCatalogueProvider:books", "AddRequestBackend:shop", "AddMediaManager:shop"],
            ((RecordingBuilder)(object)builder).Calls);
    }

    private sealed class MinimalBackend : IRequestBackend
    {
        public IReadOnlyList<string> ContentKinds { get; } = [ServiceRules.Movie];

        public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport { get; } = [new(ServiceRules.Movie, ["bookdb"], [], [])];

        public RequestValidation ValidateTargetSettings(string settingsJson) => RequestValidation.Valid(settingsJson);

        public RequestValidation ValidateOverrides(string overridesJson) => RequestValidation.Valid(overridesJson);

        public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken) =>
            Task.FromResult(RequestSendOutcome.Sent("b-1"));

        public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service, IReadOnlyList<RequestEntryQuery> entries,
            CancellationToken cancellationToken) =>
            Task.FromResult(RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Ok(new Dictionary<RequestEntryQuery, RequestEntryState>()));

        public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
            CancellationToken cancellationToken) =>
            Task.FromResult(RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Ok([]));

        public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) =>
            Task.FromResult(RequestCallResult<IReadOnlyList<RequestHolding>>.Ok([]));

        public string? HoldingQuality(HoldingQualityInput input) => null;
    }

    private sealed class MinimalManager : IMediaManager
    {
        public IReadOnlyList<string> ContentKinds { get; } = [ServiceRules.Movie];

        public IReadOnlyList<ManagerActionKind> ActionKinds { get; } = [];

        public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
            IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ManagerCoverage>>([]);

        public Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
            CancellationToken cancellationToken) =>
            Task.FromResult(ManagerCallResult<ManagerEntryFiles>.EntryNotFound());

        public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
            Task.FromResult(ManagerCallResult<bool>.EntryNotFound());

        public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
            Task.FromResult(ManagerCallResult<bool>.EntryNotFound());

        public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey,
            CancellationToken cancellationToken) =>
            Task.FromResult(ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept));
    }

    private sealed class OldAddon : IAddon
    {
        public void Configure(IAddonBuilder builder) => builder.AddCatalogueProvider<NoCatalogue>("books");
    }

    private sealed class NewAddon : IAddon
    {
        public void Configure(IAddonBuilder builder)
        {
            builder.AddRequestBackend<MinimalBackend>("shop");
            builder.AddMediaManager<MinimalManager>("shop");
        }
    }

    private abstract class NoCatalogue : ICatalogueProvider
    {
        public abstract IReadOnlyList<CatalogueList> Lists { get; }

        public abstract Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken);

        public abstract Task<CatalogueTitleInfo?> GetTitleAsync(CatalogueTitleQuery query, CancellationToken cancellationToken);

        public abstract Task<CatalogueTitleDetails?> GetTitleDetailsAsync(CatalogueDetailsQuery query, CancellationToken cancellationToken);

        public abstract Task<CataloguePerson?> GetPersonAsync(string personKey, string language, CancellationToken cancellationToken);

        public abstract Task<IReadOnlyList<CatalogueTitle>?> GetPersonTitlesAsync(string personKey, string language, CancellationToken cancellationToken);

        public abstract Task<IReadOnlyList<string>?> GetSimilarAsync(CatalogueTitleQuery query, CancellationToken cancellationToken);

        public abstract Task<IReadOnlyList<CatalogueAiredEpisode>?> GetAiredEpisodesAsync(CatalogueAiredQuery query, CancellationToken cancellationToken);

        public abstract Task<CatalogueTitle?> SearchExactAsync(CatalogueExactSearch search, CancellationToken cancellationToken);
    }

    /// <summary>An <see cref="IAddonBuilder"/> that records each generic registration as <c>Method:argument</c>.</summary>
    public class RecordingBuilder : DispatchProxy
    {
        public List<string> Calls { get; } = [];

        public static IAddonBuilder Create() => Create<IAddonBuilder, RecordingBuilder>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            Calls.Add($"{targetMethod.Name}:{args?.FirstOrDefault()}");
            return null;
        }
    }
}
