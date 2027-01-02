using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Registries;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Watchlists;

namespace Snugshelf.Import.Tests.Registries;

public class ImportSourceMappingTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 22, 10, 30, 15, TimeSpan.Zero);

    [Fact]
    public void A_connection_round_trips_and_the_token_never_shows_in_the_contract_record()
    {
        var core = new SourceConnection(new Uri("http://media.example.org:32400/"), "secret-token-1");

        var contract = ImportSourceMapping.ToContract(core);

        Assert.Equal(new Uri("http://media.example.org:32400/"), contract.Url);
        Assert.Equal("secret-token-1", contract.Token);
        Assert.DoesNotContain("secret-token-1", contract.ToString(), StringComparison.Ordinal);
        Assert.Equal(core, ImportSourceMapping.ToCore(contract));
    }

    [Theory]
    [InlineData(SourcePlatform.Posix, "posix")]
    [InlineData(SourcePlatform.Windows, "windows")]
    [InlineData(SourcePlatform.MacOs, "macos")]
    public void Source_info_round_trips_with_every_platform(SourcePlatform platform, string expected)
    {
        var core = new SourceInfo("instance-1", "1.42.0", platform,
            [new SourceLibrary("1", "Movies", ImportItemKind.Movie, At), new SourceLibrary("2", "Shows", ImportItemKind.Show, null)]);

        var contract = ImportSourceMapping.ToContract(core);

        Assert.Equal(expected, contract.Platform);
        Assert.Equal(["movie", "show"], contract.Libraries.Select(l => l.Kind));
        Assert.Equivalent(core, ImportSourceMapping.ToCore(contract), strict: true);
    }

    [Theory]
    [InlineData(ImportItemKind.Movie, "movie")]
    [InlineData(ImportItemKind.Show, "show")]
    [InlineData(ImportItemKind.Season, "season")]
    [InlineData(ImportItemKind.Episode, "episode")]
    public void Every_item_kind_maps_to_its_contract_string_and_back(ImportItemKind kind, string expected)
    {
        Assert.Equal(expected, ImportSourceMapping.ToContractItemKind(kind));
        Assert.Equal(kind, ImportSourceMapping.ToCoreItemKind(expected));
    }

    [Theory]
    [InlineData("clip")]
    [InlineData("Movie")]
    [InlineData("")]
    public void An_unknown_item_kind_is_refused_as_a_failed_source(string kind)
    {
        var refused = Assert.Throws<SourceUnavailableException>(() => ImportSourceMapping.ToCore(new ImportItem("k", "1", kind, new Dictionary<string, string>(), null, null, null, null, null, false)));

        Assert.Equal("import.source_failed", refused.Code);
        Assert.Equal($"The import source returned the unknown item kind '{kind}'.", refused.Message);
    }

    [Fact]
    public void Unknown_platforms_watchlist_kinds_and_access_values_are_refused_and_long_values_are_cut_in_the_message()
    {
        var platform = Assert.Throws<SourceUnavailableException>(() => ImportSourceMapping.ToCorePlatform("linux"));
        var watchlist = Assert.Throws<SourceUnavailableException>(() => ImportSourceMapping.ToCoreWatchlistKind("show"));
        var access = Assert.Throws<SourceUnavailableException>(() => ImportSourceMapping.ToCoreAccess((ImportAccountAccess)7));
        var library = Assert.Throws<SourceUnavailableException>(() => ImportSourceMapping.ToCore(new ImportLibrary("1", "x", new string('a', 100), null)));

        Assert.Equal(["import.source_failed"], new[] { platform.Code, watchlist.Code, access.Code, library.Code }.Distinct());
        Assert.Equal("The import source returned the unknown platform 'linux'.", platform.Message);
        Assert.Equal("The import source returned the unknown watchlist kind 'show'.", watchlist.Message);
        Assert.Equal("The import source returned the unknown account access '7'.", access.Message);
        Assert.Equal($"The import source returned the unknown item kind '{new string('a', 64)}'.", library.Message);
    }

    [Theory]
    [InlineData(SourceAccountAccess.Full, ImportAccountAccess.Full)]
    [InlineData(SourceAccountAccess.HistoryOnly, ImportAccountAccess.HistoryOnly)]
    [InlineData(SourceAccountAccess.Unavailable, ImportAccountAccess.Unavailable)]
    public void An_account_round_trips_with_every_access(SourceAccountAccess access, ImportAccountAccess expected)
    {
        var core = new SourceAccount("42", "Ann", "ann@example.org", access);

        var contract = ImportSourceMapping.ToContract(core);

        Assert.Equal(new ImportAccount("42", "Ann", "ann@example.org", expected), contract);
        Assert.Equal(core, ImportSourceMapping.ToCore(contract));
    }

    [Fact]
    public void An_episode_item_round_trips_with_its_ids_numbers_and_orderings()
    {
        var core = new SourceItem("7:plex://episode/1", "7", ImportItemKind.Episode,
            new Dictionary<string, string> { ["tvdb"] = "555", ["imdb"] = "tt1" },
            new SourceEpisode(new Dictionary<string, string> { ["tvdb"] = "81189" }, 2, 5, "file", "tvdb.aired"),
            "/media/shows/S02E05.mkv", "Pilot", 2011, At, true);

        var contract = ImportSourceMapping.ToContract(core);

        Assert.Equal("episode", contract.Kind);
        Assert.Equal("555", contract.ExternalIds["tvdb"]);
        Assert.Equal((2, 5, "file", "tvdb.aired"), (contract.Episode!.Season, contract.Episode.Episode, contract.Episode.Numbering, contract.Episode.Ordering));
        Assert.Equivalent(core, ImportSourceMapping.ToCore(contract), strict: true);
    }

    [Fact]
    public void A_movie_item_without_episode_round_trips()
    {
        var core = new SourceItem("rk:9", "1", ImportItemKind.Movie, new Dictionary<string, string>(), null, null, null, null, null, false);

        var back = ImportSourceMapping.ToCore(ImportSourceMapping.ToContract(core));

        Assert.Null(back.Episode);
        Assert.Equivalent(core, back, strict: true);
    }

    [Fact]
    public void A_state_round_trips_with_every_play()
    {
        var core = new ImportedState("1:guid", true, At, 3, At.AddDays(1), 12_345_678, 80,
            [new SourcePlay("h1:100", At), new SourcePlay("h2:200", At.AddHours(2))]);

        var contract = ImportSourceMapping.ToContract(core);

        Assert.Equal([new ImportPlay("h1:100", At), new ImportPlay("h2:200", At.AddHours(2))], contract.Plays);
        Assert.Equal((true, 3, 12_345_678L, 80), (contract.Watched, contract.PlayCount, contract.PositionTicks, contract.Rating));
        Assert.Equivalent(core, ImportSourceMapping.ToCore(contract), strict: true);
    }

    [Fact]
    public void A_state_query_gets_fresh_counters_and_finished_counters_are_added_to_the_caller()
    {
        var callerCounters = new SourceReadCounters();
        callerCounters.AddSkippedEntries(4);
        var core = new StateQuery(["1", "2"], At, ["a"], callerCounters);

        var contract = ImportSourceMapping.ToContract(core);

        Assert.Equal(["1", "2"], contract.LibraryKeys);
        Assert.Equal(At, contract.Since);
        Assert.Equal(["a"], contract.SourceItemKeys!);
        Assert.Equal((0L, 0L), (contract.Counters!.PlaysWithoutSourceItem, contract.Counters.SkippedEntries));
        Assert.Null(ImportSourceMapping.ToContract(new StateQuery(["1"])).Counters);

        contract.Counters.AddPlaysWithoutSourceItem(2);
        contract.Counters.AddSkippedEntries(1);
        ImportSourceMapping.AddTo(contract.Counters, callerCounters);
        Assert.Equal((2L, 5L), (callerCounters.PlaysWithoutSourceItem, callerCounters.SkippedEntries));

        var back = ImportSourceMapping.ToCore(contract);
        Assert.Equal(["1", "2"], back.LibraryKeys);
        Assert.Equal(At, back.Since);
        Assert.Equal((0L, 0L), (back.Counters!.PlaysWithoutSourceItem, back.Counters.SkippedEntries));
        var contractTarget = new ImportReadCounters();
        ImportSourceMapping.AddTo(callerCounters, contractTarget);
        Assert.Equal((2L, 5L), (contractTarget.PlaysWithoutSourceItem, contractTarget.SkippedEntries));
    }

    [Fact]
    public void An_activity_round_trips()
    {
        var core = new SourceActivity("42", "1:guid", 900);

        Assert.Equal(new ImportActivity("42", "1:guid", 900), ImportSourceMapping.ToContract(core));
        Assert.Equal(core, ImportSourceMapping.ToCore(ImportSourceMapping.ToContract(core)));
    }

    [Theory]
    [InlineData(DiscoverKind.Movie, "movie")]
    [InlineData(DiscoverKind.Show, "series")]
    public void A_watchlist_read_round_trips_with_every_kind(DiscoverKind kind, string expected)
    {
        var core = new WatchlistRead(
            [new WatchlistEntry(kind, "Dune", 2021, [new WatchlistExternalId("tmdb", "438631"), new WatchlistExternalId("imdb", "tt1160419")], At)],
            false);

        var contract = ImportSourceMapping.ToContract(core);

        Assert.Equal(expected, contract.Entries[0].Kind);
        Assert.Equal([new ImportExternalId("tmdb", "438631"), new ImportExternalId("imdb", "tt1160419")], contract.Entries[0].ExternalIds);
        Assert.Equivalent(core, ImportSourceMapping.ToCore(contract), strict: true);
        Assert.True(ImportSourceMapping.ToCore(ImportWatchlistRead.Hidden).Private);
    }

    [Fact]
    public void A_profile_round_trips()
    {
        var core = new SourceAccountProfile("Ann", new Uri("https://example.org/a.png"));

        Assert.Equal(new ImportAccountProfile("Ann", new Uri("https://example.org/a.png")), ImportSourceMapping.ToContract(core));
        Assert.Equal(core, ImportSourceMapping.ToCore(ImportSourceMapping.ToContract(core)));
    }

    [Fact]
    public void Self_import_records_round_trip_and_tokens_never_show_in_the_contract_records()
    {
        var pin = new SelfImportPin("p1", "ABCD", new Uri("https://example.org/link"), At);
        var check = new SelfImportPinCheck("user-token-9", false);
        var identity = new SelfImportIdentity("acc-1", "Ann");
        var server = new SelfImportServer("machine-1", "Home", true, "server-token-7");
        var playlist = new SourcePlaylist("pl1", "Favourites", ["1:a", "1:b"]);

        var contractCheck = ImportSourceMapping.ToContract(check);
        var contractServer = ImportSourceMapping.ToContract(server);

        Assert.Equal("user-token-9", contractCheck.Token);
        Assert.DoesNotContain("user-token-9", contractCheck.ToString(), StringComparison.Ordinal);
        Assert.Equal("server-token-7", contractServer.AccessToken);
        Assert.DoesNotContain("server-token-7", contractServer.ToString(), StringComparison.Ordinal);
        Assert.Equal(pin, ImportSourceMapping.ToCore(ImportSourceMapping.ToContract(pin)));
        Assert.Equal(check, ImportSourceMapping.ToCore(contractCheck));
        Assert.Equal(identity, ImportSourceMapping.ToCore(ImportSourceMapping.ToContract(identity)));
        Assert.Equal(server, ImportSourceMapping.ToCore(contractServer));
        Assert.Equivalent(playlist, ImportSourceMapping.ToCore(ImportSourceMapping.ToContract(playlist)), strict: true);
    }

    [Fact]
    public void An_addon_outage_keeps_its_code_under_the_addon_id_and_a_bad_code_becomes_source_failed()
    {
        var own = ImportSourceMapping.ToCore("org.example.a", new ImportSourceUnavailableException("server.down", "The server is down."));
        var bad = ImportSourceMapping.ToCore("org.example.a", new ImportSourceUnavailableException("Server Down", "The server is down."));

        Assert.Equal("org.example.a.server.down", own.Code);
        Assert.Equal("The server is down.", own.Message);
        Assert.IsType<ImportSourceUnavailableException>(own.InnerException);
        Assert.Equal("import.source_failed", bad.Code);
        Assert.Equal("org.example.a.unreachable", ImportSourceMapping.ToCore("org.example.a", new ImportSourceUnavailableException()).Code);
    }

    [Theory]
    [InlineData(ImportFailureReason.Unreachable, "import.source_unreachable")]
    [InlineData(ImportFailureReason.Unauthorized, "import.source_unauthorized")]
    [InlineData(ImportFailureReason.BadResponse, "import.source_bad_response")]
    [InlineData(ImportFailureReason.RateLimited, "import.source_rate_limited")]
    [InlineData((ImportFailureReason)4, "import.source_failed")]
    [InlineData((ImportFailureReason)(-1), "import.source_failed")]
    public void An_addon_outage_with_a_reason_gets_the_code_of_the_host(ImportFailureReason reason, string code)
    {
        var outage = ImportSourceMapping.ToCore("org.example.a", new ImportSourceUnavailableException(reason, "The server is down."));

        Assert.Equal((code, "The server is down."), (outage.Code, outage.Message));
    }

    [Fact]
    public void The_longest_path_of_the_contract_fits_the_column_of_the_source_item() =>
        Assert.Equal(LibraryFolder.MaxPathLength, ImportRules.MaxPathLength);
}
