using System.Reflection;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Users;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Events;
using Snugshelf.Server.Jobs;

namespace Snugshelf.Server.Tests;

/// <summary>
/// SSE-Ausgabe je Client-Event-Typ (Review 2026-11-24 R-N10): Name, Feldnamen und Werte so, wie die WebUI sie liest
/// (<c>web/src/ui/items.ts</c>, <c>ui/jobs.ts</c>, <c>import/model.ts</c>, <c>cleanup/events.ts</c>, <c>player/sessionEvents.ts</c>),
/// mit den JSON-Optionen des echten Hosts. Ein neuer Typ oder eine neue Event-Klasse ohne Fall hier macht den Test rot.
/// </summary>
public sealed class EventFormatTests(SnugshelfFactory factory) : IClassFixture<SnugshelfFactory>
{
    private const string EventId = "1.0.0-boot-42";

    private static readonly Guid A = Guid.Parse("0193a1b2-0000-7000-8000-00000000000a");
    private static readonly Guid B = Guid.Parse("0193a1b2-0000-7000-8000-00000000000b");
    private static readonly Guid C = Guid.Parse("0193a1b2-0000-7000-8000-00000000000c");
    private static readonly Guid D = Guid.Parse("0193a1b2-0000-7000-8000-00000000000d");
    private static readonly DateTimeOffset T1 = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T2 = new(2026, 11, 26, 12, 5, 30, TimeSpan.Zero);

    private static readonly Dictionary<string, (IClientEvent Event, string Data)> Cases = new()
    {
        [ClientEventTypes.Notice] = (
            new AdminNoticeChanged(new AdminNoticeView(A, AdminNoticeSeverity.Warning, "import.source_unreachable", "import:x",
                "Zeile 1\nZeile 2", 3, T1, T2, null, null)),
            """{"id":"0193a1b2-0000-7000-8000-00000000000a","severity":"warning","code":"import.source_unreachable","scope":"import:x","message":"Zeile 1\nZeile 2","count":3,"createdAt":"2026-11-26T12:00:00+00:00","lastSeenAt":"2026-11-26T12:05:30+00:00","acknowledgedAt":null,"acknowledgedBy":null}"""),
        [ClientEventTypes.Job] = (
            new JobChanged(new JobView(A, "scan", JobState.WaitingForApproval, "library", B, 0.25, T1, T2, null, null,
                new Dictionary<string, long> { ["added"] = 2, ["removed"] = 0 })),
            """{"id":"0193a1b2-0000-7000-8000-00000000000a","kind":"scan","state":"waitingForApproval","targetType":"library","targetId":"0193a1b2-0000-7000-8000-00000000000b","progress":0.25,"createdAt":"2026-11-26T12:00:00+00:00","startedAt":"2026-11-26T12:05:30+00:00","finishedAt":null,"error":null,"result":{"added":2,"removed":0}}"""),
        [ClientEventTypes.ServerUpdated] = (
            new ServerUpdatedEvent(new ServerUpdatedData("1.2.3")),
            """{"version":"1.2.3"}"""),
        [ClientEventTypes.Resync] = (
            new ResyncEvent(new ResyncData(ResyncEvent.UnknownEventId)),
            """{"reason":"unknown-event-id"}"""),
        [ClientEventTypes.Item] = (
            new ItemChangedEvent(A, B, 12),
            """{"itemId":"0193a1b2-0000-7000-8000-00000000000b","libraryId":"0193a1b2-0000-7000-8000-00000000000a"}"""),
        [ClientEventTypes.ItemMerged] = (
            new ItemMergedEvent(A, B, C, null),
            """{"fromItemId":"0193a1b2-0000-7000-8000-00000000000b","itemId":"0193a1b2-0000-7000-8000-00000000000c","libraryId":"0193a1b2-0000-7000-8000-00000000000a"}"""),
        [ClientEventTypes.ItemState] = (
            new ItemStateChangedEvent(A, [B, C]),
            """{"itemIds":["0193a1b2-0000-7000-8000-00000000000b","0193a1b2-0000-7000-8000-00000000000c"]}"""),
        [ClientEventTypes.LibraryChanged] = (
            new LibraryChangedEvent(A),
            """{"libraryId":"0193a1b2-0000-7000-8000-00000000000a"}"""),
        [ClientEventTypes.Session] = (
            new SessionClientEvent(A, B, C, SessionState.Ended, SessionEndReason.Replaced),
            """{"sessionId":"0193a1b2-0000-7000-8000-00000000000b","userId":"0193a1b2-0000-7000-8000-00000000000a","itemId":"0193a1b2-0000-7000-8000-00000000000c","state":"ended","endReason":"replaced"}"""),
        [ClientEventTypes.Progress] = (
            new ProgressClientEvent(A, B, C, 36_000_000_000L, true, true),
            """{"sessionId":"0193a1b2-0000-7000-8000-00000000000b","itemId":"0193a1b2-0000-7000-8000-00000000000c","positionTicks":36000000000,"paused":true,"watched":true}"""),
        [ClientEventTypes.ImportProgress] = (
            new ImportProgressEvent(A, null, B, ImportProgressPhases.Match, 0.5,
                new Dictionary<string, long> { ["matched"] = 7, ["unmatched"] = 1 }),
            """{"jobId":"0193a1b2-0000-7000-8000-00000000000a","runId":null,"importSourceId":"0193a1b2-0000-7000-8000-00000000000b","phase":"match","progress":0.5,"counters":{"matched":7,"unmatched":1}}"""),
        [ClientEventTypes.CleanupCandidate] = (
            new CleanupCandidateClientEvent(A, B, null, CleanupCandidateState.Pending, T2),
            """{"itemId":"0193a1b2-0000-7000-8000-00000000000b","libraryId":"0193a1b2-0000-7000-8000-00000000000a","state":"pending","deleteAt":"2026-11-26T12:05:30+00:00"}"""),
        [ClientEventTypes.CleanupRun] = (
            new CleanupRunClientEvent(D, null, CleanupRunState.Paused, CleanupPausedReason.Limits, 4, 5_000_000_000L),
            """{"runId":"0193a1b2-0000-7000-8000-00000000000d","ruleId":null,"state":"paused","pausedReason":"limits","items":4,"bytes":5000000000}"""),
        [ClientEventTypes.Channel] = (
            new ChannelClientEvent(A, ChannelChange.Removed, null,
                new ChannelAudience(B, ChannelVisibility.Selected, new HashSet<Guid> { C }, 12, true, false, new HashSet<Guid> { D })),
            """{"type":"channel","channelId":"0193a1b2-0000-7000-8000-00000000000a","change":"removed"}"""),
        [ClientEventTypes.RequestChanged] = (
            new RequestChangedClientEvent(A, B, RequestChangedClientEvent.Cancelled),
            """{"requestId":"0193a1b2-0000-7000-8000-00000000000b","userId":"0193a1b2-0000-7000-8000-00000000000a","status":"cancelled"}"""),
        [ClientEventTypes.SidebarOrder] = (
            new SidebarOrderChangedEvent(A, ["playlists", "library:0193a1b2-0000-7000-8000-00000000000b", "home"]),
            """{"order":["playlists","library:0193a1b2-0000-7000-8000-00000000000b","home"]}"""),
        [ClientEventTypes.HomeCarousel] = (
            new HomeCarouselChangedEvent(A, "random", [B, A]),
            """{"mode":"random","libraryIds":["0193a1b2-0000-7000-8000-00000000000b","0193a1b2-0000-7000-8000-00000000000a"]}"""),
        [ClientEventTypes.UserLanguage] = (
            new UserLanguageChangedEvent(A, null, "de"),
            """{"language":null,"effectiveLanguage":"de"}"""),
        [ClientEventTypes.ThemeLanguage] = (
            new ThemeLanguageChangedEvent(A, true),
            """{"ownLanguage":true}"""),
        [ClientEventTypes.Notification] = (
            new NotificationClientEvent(A, NotificationClientEvent.Created, B),
            """{"change":"created","notificationId":"0193a1b2-0000-7000-8000-00000000000b"}"""),
        [ClientEventTypes.NotificationPrefs] = (
            new NotificationPrefsClientEvent(A, ["episode-aired", "youtube-video"]),
            """{"off":["episode-aired","youtube-video"]}"""),
        [ClientEventTypes.HomeShelves] = (
            new HomeShelvesChangedEvent(A, [new("watchlist", false), new("featured", true), new("app:queue", true)]),
            """{"shelves":[{"key":"watchlist","on":false},{"key":"featured","on":true},{"key":"app:queue","on":true}]}"""),
        [ClientEventTypes.UserBlocks] = (
            new UserBlocksChangedEvent(A, B, true),
            """{"userId":"0193a1b2-0000-7000-8000-00000000000b","blocked":true}"""),
        [ClientEventTypes.AddonsChanged] = (
            new AddonsChangedEvent("org.example.books", false),
            """{"addonId":"org.example.books","enabled":false}"""),
    };

    /// <summary>Addon types are <c>&lt;addonId&gt;:&lt;name&gt;</c>, not constants of <see cref="ClientEventTypes"/>; the payload goes out unchanged.</summary>
    private static readonly (IClientEvent Event, string Type, string Data) AddonCase = (
        new AddonClientEvent("org.example.full:ping", System.Text.Json.JsonDocument.Parse("""{"targetUserId":"0193a1b2-0000-7000-8000-00000000000a","n":3}""").RootElement),
        "org.example.full:ping",
        """{"targetUserId":"0193a1b2-0000-7000-8000-00000000000a","n":3}""");

    public static TheoryData<string> Types => [.. Cases.Keys];

    private string Format(IClientEvent clientEvent) =>
        EventStreamEndpoints.Format(new OutgoingEvent(EventId, clientEvent),
            factory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions);

    [Theory]
    [MemberData(nameof(Types))]
    public void Formats_the_event_as_the_web_ui_reads_it(string type)
    {
        var (clientEvent, data) = Cases[type];

        Assert.Equal($"id: {EventId}\nevent: {type}\ndata: {data}\n\n", Format(clientEvent));
    }

    private static IEnumerable<string> AllTypes() =>
        typeof(ClientEventTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (string)f.GetRawConstantValue()!);

    [Fact]
    public void Formats_an_addon_event_with_its_namespaced_type_and_payload()
    {
        Assert.Equal($"id: {EventId}\nevent: {AddonCase.Type}\ndata: {AddonCase.Data}\n\n", Format(AddonCase.Event));
    }

    [Fact]
    public void Every_client_event_type_has_a_case()
    {
        Assert.Equal(AllTypes().Order(StringComparer.Ordinal), Cases.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_client_event_type_is_described_in_the_openapi_document()
    {
        Assert.All(AllTypes(), t => Assert.Contains($"- `{t}`: ", EventStreamEndpoints.Description, StringComparison.Ordinal));
    }

    [Fact]
    public void Every_client_event_class_has_a_case()
    {
        var covered = Cases.Values.Select(c => c.Event.GetType()).Append(AddonCase.Event.GetType()).ToHashSet();
        var server = typeof(EventStreamEndpoints).Assembly;
        var classes = server.GetReferencedAssemblies()
            .Where(a => a.Name!.StartsWith("Snugshelf.", StringComparison.Ordinal))
            .Select(Assembly.Load)
            .Append(server)
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IClientEvent).IsAssignableFrom(t))
            .ToList();

        Assert.Contains(typeof(JobChanged), classes);
        Assert.All(classes, t => Assert.True(covered.Contains(t), $"no format case for {t.FullName}"));
    }

    [Fact]
    public void A_line_break_in_a_value_stays_inside_the_single_data_line()
    {
        var output = Format(Cases[ClientEventTypes.Notice].Event);

        Assert.Equal(["id: " + EventId, "event: notice", "data: " + Cases[ClientEventTypes.Notice].Data, "", ""], output.Split('\n'));
    }
}
