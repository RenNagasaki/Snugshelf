using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Tests.Services;

namespace Snugshelf.Addons.Abstractions.Tests.Imports;

/// <summary>The rules, records and default members of import sources (contract 1.6.0).</summary>
public sealed class ImportContractTests
{
    private static readonly ImportConnection Connection = new(new Uri("http://192.0.2.20:32400"), "secret-token-1");

    [Theory]
    [InlineData("fullimport", true)]
    [InlineData("0plex", true)]
    [InlineData("my-source", true)]
    [InlineData("Full", false)]
    [InlineData("-a", false)]
    [InlineData("a b", false)]
    [InlineData("a.b", false)]
    [InlineData("a_b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Source_names_are_lower_case_names_with_dashes(string? name, bool valid)
    {
        var regex = name is not null && Regex.IsMatch(name, ImportRules.SourceNamePattern);

        Assert.Equal((valid, valid, valid), (ImportRules.IsValidSourceName(name), FeedRules.IsValidSourceName(name), regex));
    }

    [Fact]
    public void Source_names_end_at_32_characters_below_the_local_name_rule()
    {
        var name = "a" + new string('b', 31);

        Assert.Equal(
            (true, false, true),
            (ImportRules.IsValidSourceName(name), ImportRules.IsValidSourceName(name + "b"), AddonNames.IsValidLocalName(name + "b")));
    }

    public static TheoryData<string, int> KeyWidths => new()
    {
        { "library", 256 },
        { "account", 200 },
        { "item", 512 },
        { "play", 512 },
        { "instance", 256 },
        { "externalIdValue", 256 },
        { "playlistImportKey", 300 },
    };

    [Theory]
    [MemberData(nameof(KeyWidths))]
    public void Keys_end_at_the_width_of_their_narrowest_column(string key, int width)
    {
        var check = KeyCheck(key);

        Assert.Equal((true, false, false), (check(new string('k', width)), check(new string('k', width + 1)), check("")));
    }

    [Theory]
    [InlineData("library")]
    [InlineData("account")]
    [InlineData("item")]
    [InlineData("play")]
    [InlineData("instance")]
    [InlineData("externalIdValue")]
    [InlineData("playlistImportKey")]
    public void Keys_refuse_control_characters_and_null(string key)
    {
        var check = KeyCheck(key);

        Assert.Equal((true, false, false, false), (check("a/b c:\u00e4"), check("a\nb"), check("a\u0000"), check(null)));
    }

    [Fact]
    public void Titles_end_at_500_characters()
    {
        Assert.Equal(
            (true, true, false, false),
            (ImportRules.IsValidTitle(new string('t', 500)), ImportRules.IsValidTitle(""), ImportRules.IsValidTitle(new string('t', 501)), ImportRules.IsValidTitle(null)));
    }

    [Fact]
    public void Paths_and_opaque_values_have_the_widths_the_host_checks() =>
        Assert.Equal((1024, 4096), (ImportRules.MaxPathLength, ImportRules.MaxOpaqueLength));

    [Theory]
    [InlineData(ImportFailureReason.Unreachable, "unreachable")]
    [InlineData(ImportFailureReason.Unauthorized, "unauthorized")]
    [InlineData(ImportFailureReason.BadResponse, "bad_response")]
    [InlineData(ImportFailureReason.RateLimited, "rate_limited")]
    public void An_outage_with_a_reason_carries_its_local_code(ImportFailureReason reason, string code)
    {
        var inner = new InvalidOperationException("inner");

        var outage = new ImportSourceUnavailableException(reason, "The server failed.", inner);

        Assert.Equal((reason, code, "The server failed.", inner), (outage.Reason, outage.Code, outage.Message, outage.InnerException));
        Assert.True(ImportRules.IsValidFailureCode(outage.Code));
    }

    [Fact]
    public void An_outage_without_a_reason_has_none() =>
        Assert.Equal((null, "pin_expired"), (new ImportSourceUnavailableException("pin_expired", "The PIN expired.").Reason,
            new ImportSourceUnavailableException("pin_expired", "The PIN expired.").Code));

    [Theory]
    [InlineData("tmdb", true)]
    [InlineData("bookdb", true)]
    [InlineData("tvdb.aired", true)]
    [InlineData("my-db2", true)]
    [InlineData("TMDB", false)]
    [InlineData(".tmdb", false)]
    [InlineData("tm_db", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void External_id_providers_follow_the_provider_id_alphabet(string? provider, bool valid)
    {
        var regex = provider is not null && Regex.IsMatch(provider, ImportRules.ExternalIdProviderPattern);

        Assert.Equal((valid, valid), (ImportRules.IsValidExternalIdProvider(provider), regex));
    }

    [Fact]
    public void External_id_providers_end_at_32_characters()
    {
        var provider = "a" + new string('b', 31);

        Assert.Equal((true, false), (ImportRules.IsValidExternalIdProvider(provider), ImportRules.IsValidExternalIdProvider(provider + "b")));
    }

    [Theory]
    [InlineData("unreachable", true)]
    [InlineData("pin_expired.2", true)]
    [InlineData("Unreachable", false)]
    [InlineData("_down", false)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    public void Failure_codes_are_lower_case_with_dots_dashes_and_underscores(string code, bool valid) =>
        Assert.Equal((valid, valid), (ImportRules.IsValidFailureCode(code), Regex.IsMatch(code, ImportRules.FailureCodePattern)));

    [Fact]
    public void Failure_codes_end_at_64_characters()
    {
        var code = "a" + new string('b', 63);

        Assert.Equal((true, false), (ImportRules.IsValidFailureCode(code), ImportRules.IsValidFailureCode(code + "b")));
    }

    [Fact]
    public void Value_sets_hold_the_stored_strings()
    {
        Assert.Equal(["movie", "show", "season", "episode"], ImportItemKinds.All);
        Assert.Equal(["posix", "windows", "macos"], ImportRules.Platforms);
        Assert.Equal(("movie", "series"), (ImportWatchlistKinds.Movie, ImportWatchlistKinds.Series));
        Assert.Equal(
            (true, false, true, false, true, false, true, false),
            (ImportItemKinds.IsKnown("season"), ImportItemKinds.IsKnown("Movie"), ImportItemKinds.IsLibraryKind("show"), ImportItemKinds.IsLibraryKind("episode"),
                ImportRules.IsPlatform("macos"), ImportRules.IsPlatform("linux"), ImportWatchlistKinds.IsKnown("series"), ImportWatchlistKinds.IsKnown("show")));
    }

    [Fact]
    public void Tokens_stay_out_of_the_text_of_their_records()
    {
        var check = new ImportPinCheck("secret-token-2", false);
        var server = new ImportServer("machine-1", "Home", true, "secret-token-3");

        Assert.Equal(
            ("ImportConnection { Url = http://192.0.2.20:32400/ }", "ImportPinCheck { Expired = False }",
                "ImportServer { MachineIdentifier = machine-1, Name = Home, Owned = True }"),
            (Connection.ToString(), check.ToString(), server.ToString()));
        Assert.Equal("{\"MachineIdentifier\":\"machine-1\",\"Name\":\"Home\",\"Owned\":true}", JsonSerializer.Serialize(server));
    }

    [Fact]
    public void Records_with_tokens_still_compare_by_every_member()
    {
        Assert.Equal(Connection, new ImportConnection(new Uri("http://192.0.2.20:32400"), "secret-token-1"));
        Assert.NotEqual(Connection, Connection with { Token = "other" });
        Assert.NotEqual(new ImportServer("m", "n", true, "a"), new ImportServer("m", "n", true, "b"));
    }

    [Fact]
    public void Read_counters_add_up_across_threads()
    {
        var counters = new ImportReadCounters();

        Parallel.For(0, 100, new ParallelOptions { MaxDegreeOfParallelism = 4 }, _ =>
        {
            counters.AddPlaysWithoutSourceItem();
            counters.AddSkippedEntries(2);
        });

        Assert.Equal((100L, 200L), (counters.PlaysWithoutSourceItem, counters.SkippedEntries));
    }

    [Fact]
    public void The_unavailable_exception_keeps_its_local_code()
    {
        var inner = new InvalidOperationException("socket");

        var coded = new ImportSourceUnavailableException("pin_expired", "The PIN expired.", inner);
        var plain = new ImportSourceUnavailableException("The server refused.");

        Assert.Equal(
            ("pin_expired", "The PIN expired.", (Exception?)inner, "unreachable", "The server refused."),
            (coded.Code, coded.Message, coded.InnerException, plain.Code, plain.Message));
        Assert.Throws<ArgumentException>(() => new ImportSourceUnavailableException(" ", "x"));
    }

    [Fact]
    public void A_hidden_watchlist_is_private_and_empty()
    {
        Assert.Equal((true, 0), (ImportWatchlistRead.Hidden.Private, ImportWatchlistRead.Hidden.Entries.Count));
    }

    [Fact]
    public async Task An_import_source_with_only_the_required_members_supports_no_active_sessions()
    {
        IImportSource source = new MinimalSource();

        var sessions = await source.GetActiveSessionsAsync(Connection, TestContext.Current.CancellationToken);

        Assert.Null(sessions);
    }

    [Fact]
    public void An_addon_of_contract_1_5_that_implements_neither_point_configures_without_them()
    {
        var builder = ServiceContractTests.RecordingBuilder.Create();

        new OldAddon().Configure(builder);
        new NewAddon().Configure(builder);

        Assert.Equal(
            ["AddRequestBackend:shop", "AddImportSource:fullimport", "AddImportWatchlists:fullimport", "AddImportAccountProfiles:fullimport",
                "AddImportSelfImport:fullimport", "AddFeedSource:fullfeed"],
            ((ServiceContractTests.RecordingBuilder)(object)builder).Calls);
    }

    private static Func<string?, bool> KeyCheck(string key) => key switch
    {
        "library" => ImportRules.IsValidLibraryKey,
        "account" => ImportRules.IsValidAccountKey,
        "item" => ImportRules.IsValidItemKey,
        "play" => ImportRules.IsValidPlayKey,
        "instance" => ImportRules.IsValidSourceInstanceKey,
        "externalIdValue" => ImportRules.IsValidExternalIdValue,
        "playlistImportKey" => ImportRules.IsValidPlaylistImportKey,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };

    private sealed class MinimalSource : IImportSource
    {
        public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken) =>
            Task.FromResult(new ImportSourceInfo("instance-1", null, ImportRules.Posix, []));

        public IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, CancellationToken cancellationToken) => Empty<ImportAccount>();

        public IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, CancellationToken cancellationToken) => Empty<ImportItem>();

        public IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query,
            CancellationToken cancellationToken) =>
            Empty<ImportState>();

        private static async IAsyncEnumerable<T> Empty<T>([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            cancellationToken.ThrowIfCancellationRequested();
            yield break;
        }
    }

    private abstract class NoWatchlists : IImportWatchlists
    {
        public abstract Task<ImportWatchlistRead> ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken);
    }

    private abstract class NoProfiles : IImportAccountProfiles
    {
        public abstract Task<ImportAccountProfile?> GetAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken);

        public abstract Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken);
    }

    private abstract class NoSelfImport : IImportSelfImport
    {
        public abstract Task<ImportPin> CreatePinAsync(CancellationToken cancellationToken);

        public abstract Task<ImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken);

        public abstract Task<ImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken);

        public abstract Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, CancellationToken cancellationToken);

        public abstract Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken);

        public abstract string AccountKeyOn(ImportIdentity identity, ImportServer server);

        public abstract Task<IReadOnlyList<ImportPlaylist>> GetPlaylistsAsync(ImportConnection userConnection, CancellationToken cancellationToken);

        public abstract string PlaylistImportKey(string machineIdentifier, ImportPlaylist playlist);
    }

    private abstract class NoFeed : IFeedSource
    {
        public abstract IReadOnlyList<string> LibraryTypes { get; }

        public abstract Task<FeedResolution> ResolveAsync(FeedResolveQuery query, CancellationToken cancellationToken);

        public abstract Task<FeedFetchResult> FetchAsync(FeedFetchContext context, CancellationToken cancellationToken);

        public abstract Task<FeedPlayTarget?> GetPlayTargetAsync(FeedPlayQuery query, CancellationToken cancellationToken);
    }

    private abstract class NoBackend : IRequestBackend
    {
        public abstract IReadOnlyList<string> ContentKinds { get; }

        public abstract IReadOnlyList<RequestCatalogueSupport> CatalogueSupport { get; }

        public abstract RequestValidation ValidateTargetSettings(string settingsJson);

        public abstract RequestValidation ValidateOverrides(string overridesJson);

        public abstract Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken);

        public abstract Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(Abstractions.Services.ServiceRecord service,
            IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken);

        public abstract Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(Abstractions.Services.ServiceRecord service, IReadOnlyList<string> entryKeys,
            CancellationToken cancellationToken);

        public abstract Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(Abstractions.Services.ServiceRecord service, CancellationToken cancellationToken);

        public abstract string? HoldingQuality(HoldingQualityInput input);
    }

    private sealed class OldAddon : IAddon
    {
        public void Configure(IAddonBuilder builder) => builder.AddRequestBackend<NoBackend>("shop");
    }

    private sealed class NewAddon : IAddon
    {
        public void Configure(IAddonBuilder builder)
        {
            builder.AddImportSource<MinimalSource>("fullimport");
            builder.AddImportWatchlists<NoWatchlists>("fullimport");
            builder.AddImportAccountProfiles<NoProfiles>("fullimport");
            builder.AddImportSelfImport<NoSelfImport>("fullimport");
            builder.AddFeedSource<NoFeed>("fullfeed");
        }
    }
}
