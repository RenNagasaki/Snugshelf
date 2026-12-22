using System.Runtime.CompilerServices;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Import.Registries;
using Snugshelf.Import.SelfImport;

namespace Snugshelf.Import.Tests.Registries;

public class ContractImportSourceAdapterTests
{
    private const string Type = "org.example.a:shelf";
    private static readonly DateTimeOffset At = new(2026, 12, 22, 10, 30, 15, TimeSpan.Zero);
    private static readonly SourceConnection Connection = new(new Uri("http://shelf.example.org/"), "token-1");
    private static readonly SourceAccount Account = new("42", "Ann", null, SourceAccountAccess.Full);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImportSourceTypeInfo Info(params string[] capabilities) => new("org.example.a", Type, false, capabilities);

    [Fact]
    public async Task Test_accounts_and_items_come_back_in_the_core_shapes()
    {
        var source = new FakeSource();
        var adapter = new ContractImportSourceAdapter(Type, source);

        var info = await adapter.TestAsync(Connection, Ct);
        var accounts = await adapter.GetAccountsAsync(Connection, Ct).ToListAsync(Ct);
        var items = await adapter.GetItemsAsync(Connection, new SourceLibrary("1", "Shows", ImportItemKind.Show, null), Ct).ToListAsync(Ct);

        Assert.Equal(Type, adapter.SourceType);
        Assert.Equal(("instance-1", SourcePlatform.Windows, ImportItemKind.Show), (info.SourceInstanceKey, info.Platform, info.Libraries[0].Kind));
        Assert.Equal([new SourceAccount("42", "Ann", null, SourceAccountAccess.HistoryOnly)], accounts);
        Assert.Equal([("e1", ImportItemKind.Episode, 3)], items.Select(i => (i.Key, i.Kind, i.Episode!.Episode)));
        Assert.Equal(new ImportConnection(new Uri("http://shelf.example.org/"), "token-1"), source.LastConnection);
        Assert.Equal(new ImportLibrary("1", "Shows", "show", null), source.LastLibrary);
    }

    [Fact]
    public async Task A_finished_state_enumeration_adds_its_counters_to_the_caller()
    {
        var source = new FakeSource();
        var counters = new SourceReadCounters();
        counters.AddPlaysWithoutSourceItem(10);
        var adapter = new ContractImportSourceAdapter(Type, source);

        var states = await adapter.GetStatesAsync(Connection, Account, new StateQuery(["1"], Counters: counters), Ct).ToListAsync(Ct);

        Assert.Equal(["s1", "s2"], states.Select(s => s.SourceItemKey));
        Assert.Equal([new SourcePlay("p1", At)], states[0].Plays);
        Assert.Equal((13L, 1L), (counters.PlaysWithoutSourceItem, counters.SkippedEntries));
        Assert.Equal(new ImportAccount("42", "Ann", null, ImportAccountAccess.Full), source.LastAccount);
    }

    [Fact]
    public async Task An_enumeration_the_caller_stops_early_copies_no_counters()
    {
        var counters = new SourceReadCounters();
        var adapter = new ContractImportSourceAdapter(Type, new FakeSource());

        var first = await adapter.GetStatesAsync(Connection, Account, new StateQuery(["1"], Counters: counters), Ct).Take(1).ToListAsync(Ct);

        Assert.Equal(["s1"], first.Select(s => s.SourceItemKey));
        Assert.Equal((0L, 0L), (counters.PlaysWithoutSourceItem, counters.SkippedEntries));
    }

    [Fact]
    public async Task A_failing_enumeration_copies_no_counters_and_passes_the_exception_on()
    {
        var counters = new SourceReadCounters();
        var adapter = new ContractImportSourceAdapter(Type, new FakeSource { FailAfterFirstState = true });
        var seen = new List<string>();

        var failure = await Assert.ThrowsAsync<SourceUnavailableException>(async () =>
        {
            await foreach (var state in adapter.GetStatesAsync(Connection, Account, new StateQuery(["1"], Counters: counters), Ct))
                seen.Add(state.SourceItemKey);
        });

        Assert.Equal("import.source_failed", failure.Code);
        Assert.Equal(["s1"], seen);
        Assert.Equal((0L, 0L), (counters.PlaysWithoutSourceItem, counters.SkippedEntries));
    }

    [Fact]
    public async Task A_query_without_counters_reads_all_states()
    {
        var adapter = new ContractImportSourceAdapter(Type, new FakeSource());

        var states = await adapter.GetStatesAsync(Connection, Account, new StateQuery(["1"]), Ct).ToListAsync(Ct);

        Assert.Equal(["s1", "s2"], states.Select(s => s.SourceItemKey));
    }

    [Fact]
    public async Task Active_sessions_map_and_an_unsupported_source_answers_null()
    {
        var supported = new ContractImportSourceAdapter(Type, new FakeSource { Sessions = [new ImportActivity("42", "s1", 77)] });
        var unsupported = new ContractImportSourceAdapter(Type, new FakeSource());

        Assert.Equal([new SourceActivity("42", "s1", 77)], await supported.GetActiveSessionsAsync(Connection, Ct));
        Assert.Null(await unsupported.GetActiveSessionsAsync(Connection, Ct));
    }

    [Fact]
    public void The_handle_adapts_exactly_the_given_capabilities()
    {
        var handle = ContractImportSourceAdapter.Handle(Info(ImportSourceCapabilities.SelfImport), new FakeSource(), null, null, new FakeSelfImport());

        Assert.Equal((Type, "org.example.a"), (handle.Type, handle.AddonId));
        Assert.Equal(Type, handle.Source.SourceType);
        Assert.Null(handle.Watchlists);
        Assert.Null(handle.AccountProfiles);
        Assert.Equal(Type, handle.SelfImport!.SourceType);
    }

    [Fact]
    public void A_handle_whose_info_does_not_match_the_given_capabilities_is_refused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() =>
            ContractImportSourceAdapter.Handle(Info(ImportSourceCapabilities.Watchlists), new FakeSource(), null, null, new FakeSelfImport()));

        Assert.Equal("The import source type 'org.example.a:shelf' lists the capabilities [watchlists] but gives [selfImport].", refused.Message);
    }

    [Fact]
    public async Task Capability_adapters_map_watchlists_profiles_and_self_import_calls()
    {
        var watchlists = new FakeWatchlists();
        var profiles = new FakeProfiles();
        var selfImport = new FakeSelfImport();
        var handle = ContractImportSourceAdapter.Handle(
            Info(ImportSourceCapabilities.Watchlists, ImportSourceCapabilities.AccountProfiles, ImportSourceCapabilities.SelfImport),
            new FakeSource(), watchlists, profiles, selfImport);

        var read = await handle.Watchlists!.ReadAsync(Connection, Account, Ct);
        var profile = await handle.AccountProfiles!.GetAsync(Connection, Account, Ct);
        var unknownProfile = await handle.AccountProfiles.GetAsync(Connection, Account with { Key = "unknown" }, Ct);
        var picture = await handle.AccountProfiles.DownloadPictureAsync(new Uri("https://example.org/a.png"), 5, Ct);
        var self = handle.SelfImport!;
        var pin = await self.CreatePinAsync(Ct);
        var check = await self.CheckPinAsync("p1", Ct);
        var identity = await self.GetIdentityAsync("user-token", Ct);
        var servers = await self.GetServersAsync("user-token", Ct);
        var own = await self.ReadOwnWatchlistAsync("user-token", Ct);
        var playlists = await self.GetPlaylistsAsync(Connection, Ct);

        Assert.Equal((Core.Entities.DiscoverKind.Show, "Dark"), (read.Entries[0].Kind, read.Entries[0].Title));
        Assert.Equal(new Watchlists.SourceAccountProfile("Ann", null), profile);
        Assert.Null(unknownProfile);
        Assert.Equal(new byte[] { 1, 2, 3 }, picture);
        Assert.Equal(("p1", "ABCD"), (pin.PinId, pin.Code));
        Assert.Equal(new SelfImportPinCheck("tok", false), check);
        Assert.Equal(new SelfImportIdentity("acc-1", "Ann"), identity);
        Assert.Equal([new SelfImportServer("m1", "Home", true, "st")], servers);
        Assert.True(own.Private);
        Assert.Equal(["1:a"], playlists[0].SourceItemKeys);
        Assert.Equal("acc-1@m1", self.AccountKeyOn(identity, servers[0]));
        Assert.Equal("m1/pl1", self.PlaylistImportKey("m1", playlists[0]));
        Assert.Equal("user-token", selfImport.LastToken);
    }

    private sealed class FakeSource : IImportSource
    {
        public bool FailAfterFirstState { get; init; }

        public IReadOnlyList<ImportActivity>? Sessions { get; init; }

        public ImportConnection? LastConnection { get; private set; }

        public ImportLibrary? LastLibrary { get; private set; }

        public ImportAccount? LastAccount { get; private set; }

        public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken)
        {
            LastConnection = connection;
            return Task.FromResult(new ImportSourceInfo("instance-1", "2.0", ImportRules.Windows, [new ImportLibrary("1", "Shows", "show", null)]));
        }

        public async IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return new ImportAccount("42", "Ann", null, ImportAccountAccess.HistoryOnly);
        }

        public async IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            LastLibrary = library;
            await Task.Yield();
            yield return new ImportItem("e1", "1", "episode", new Dictionary<string, string>(),
                new ImportEpisode(new Dictionary<string, string>(), 1, 3, null, null), null, null, null, null, false);
        }

        public async IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            LastAccount = account;
            query.Counters?.AddPlaysWithoutSourceItem(3);
            query.Counters?.AddSkippedEntries();
            await Task.Yield();
            yield return new ImportState("s1", true, At, 1, At, 0, null, [new ImportPlay("p1", At)]);
            if (FailAfterFirstState)
                throw new SourceUnavailableException("import.source_failed", "The addon failed.");
            yield return new ImportState("s2", false, null, 0, null, 100, 60, []);
        }

        public Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken) =>
            Task.FromResult(Sessions);
    }

    private sealed class FakeWatchlists : IImportWatchlists
    {
        public Task<ImportWatchlistRead> ReadAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
            Task.FromResult(new ImportWatchlistRead([new ImportWatchlistEntry("series", "Dark", 2017, [new ImportExternalId("tmdb", "70523")], null)], false));
    }

    private sealed class FakeProfiles : IImportAccountProfiles
    {
        public Task<ImportAccountProfile?> GetAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken) =>
            Task.FromResult(account.Key == "42" ? new ImportAccountProfile("Ann", null) : null);

        public Task<byte[]?> DownloadPictureAsync(Uri picture, int maxBytes, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>([.. new byte[] { 1, 2, 3, 4, 5, 6 }.Take(Math.Min(maxBytes, 3))]);
    }

    private sealed class FakeSelfImport : IImportSelfImport
    {
        public string? LastToken { get; private set; }

        public Task<ImportPin> CreatePinAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ImportPin("p1", "ABCD", new Uri("https://example.org/link"), At));

        public Task<ImportPinCheck> CheckPinAsync(string pinId, CancellationToken cancellationToken) =>
            Task.FromResult(new ImportPinCheck(pinId == "p1" ? "tok" : null, false));

        public Task<ImportIdentity> GetIdentityAsync(string token, CancellationToken cancellationToken)
        {
            LastToken = token;
            return Task.FromResult(new ImportIdentity("acc-1", "Ann"));
        }

        public Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ImportServer>>([new ImportServer("m1", "Home", true, "st")]);

        public Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, CancellationToken cancellationToken) =>
            Task.FromResult(ImportWatchlistRead.Hidden);

        public string AccountKeyOn(ImportIdentity identity, ImportServer server) => $"{identity.AccountId}@{server.MachineIdentifier}";

        public Task<IReadOnlyList<ImportPlaylist>> GetPlaylistsAsync(ImportConnection userConnection, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ImportPlaylist>>([new ImportPlaylist("pl1", "Favourites", ["1:a"])]);

        public string PlaylistImportKey(string machineIdentifier, ImportPlaylist playlist) => $"{machineIdentifier}/{playlist.Key}";
    }
}
