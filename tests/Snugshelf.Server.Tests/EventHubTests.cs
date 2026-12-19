using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Users;
using Snugshelf.Server.Api;
using Snugshelf.Server.Events;

namespace Snugshelf.Server.Tests;

/// <summary>Puffer, Wiederaufnahme und Sichtbarkeit des <see cref="EventHub"/> ohne HTTP.</summary>
public sealed class EventHubTests : IDisposable
{
    private static readonly EventSubscriber Admin = new(Guid.CreateVersion7(), IsAdmin: true);
    private static readonly EventSubscriber User = new(Guid.CreateVersion7(), IsAdmin: false);

    private readonly InProcessEventBus _bus = new(NullLogger<InProcessEventBus>.Instance);
    private readonly EventHub _hub;

    public EventHubTests() => _hub = CreateHub("1.0.0+abc", bufferCapacity: 3, connectionCapacity: 4);

    private EventHub CreateHub(string version, int bufferCapacity, int connectionCapacity) =>
        new(_bus, new EventVisibility(new FakeItemVisibilityCache(), NoClientEventRules.Instance), new SystemInfo(), NullLogger<EventHub>.Instance, version, bufferCapacity, connectionCapacity);

    private static AdminNoticeChanged Notice(string code) => new(new AdminNoticeView(
        Guid.CreateVersion7(), AdminNoticeSeverity.Info, code, string.Empty, "m", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null));

    private static List<OutgoingEvent> Drain(EventConnection connection)
    {
        var events = new List<OutgoingEvent>();
        while (connection.Reader.TryRead(out var e))
            events.Add(e);
        return events;
    }

    private string Id(long sequence) => $"{_hub.VersionTag}-{_hub.BootId}-{sequence}";

    [Fact]
    public void Ids_carry_version_and_boot_and_count_up()
    {
        using var admin = _hub.Connect(Admin, null);

        _bus.Publish(Notice("a"));
        _bus.Publish(Notice("b"));

        Assert.Equal([Id(1), Id(2)], Drain(admin).Select(e => e.Id));
    }

    [Fact]
    public void Boot_id_differs_per_start()
    {
        using var other = CreateHub("1.0.0+abc", 3, 4);

        Assert.Equal(_hub.VersionTag, other.VersionTag);
        Assert.NotEqual(_hub.BootId, other.BootId);
    }

    [Fact]
    public void Resume_replays_only_events_after_the_id()
    {
        _bus.Publish(Notice("a"));
        _bus.Publish(Notice("b"));
        _bus.Publish(Notice("c"));

        using var admin = _hub.Connect(Admin, Id(1));

        Assert.Equal(["b", "c"], Drain(admin).Select(e => ((AdminNoticeView)e.Event.Data).Code));
    }

    [Fact]
    public void Resume_at_the_latest_id_replays_nothing()
    {
        _bus.Publish(Notice("a"));

        using var admin = _hub.Connect(Admin, Id(1));

        Assert.Empty(Drain(admin));
    }

    [Fact]
    public void Resume_does_not_replay_invisible_events()
    {
        _bus.Publish(Notice("a"));

        using var user = _hub.Connect(User, Id(0));

        Assert.Empty(Drain(user));
    }

    [Fact]
    public void Buffer_overflow_yields_resync()
    {
        for (var i = 0; i < 5; i++)
            _bus.Publish(Notice($"n{i}"));

        // Puffer 3: Events 3 bis 5 liegen noch, nach ID 1 fehlt Event 2.
        using var admin = _hub.Connect(Admin, Id(1));

        var resync = Assert.Single(Drain(admin));
        Assert.Equal(ClientEventTypes.Resync, resync.Event.EventType);
        Assert.Equal(ResyncEvent.Overflow, ((ResyncData)resync.Event.Data).Reason);
        Assert.Equal(Id(5), resync.Id);
    }

    [Fact]
    public void Id_from_the_future_yields_resync()
    {
        using var admin = _hub.Connect(Admin, Id(42));

        Assert.Equal(ClientEventTypes.Resync, Assert.Single(Drain(admin)).Event.EventType);
    }

    [Fact]
    public void Id_of_another_version_yields_server_updated_and_resync()
    {
        using var older = CreateHub("0.9.0+old", 3, 4);

        using var user = _hub.Connect(User, $"{older.VersionTag}-{older.BootId}-7");

        Assert.Equal([ClientEventTypes.ServerUpdated, ClientEventTypes.Resync], Drain(user).Select(e => e.Event.EventType));
    }

    [Fact]
    public void Same_version_other_boot_yields_only_resync()
    {
        using var previousBoot = CreateHub("1.0.0+abc", 3, 4);

        using var user = _hub.Connect(User, $"{previousBoot.VersionTag}-{previousBoot.BootId}-1");

        Assert.Equal([ClientEventTypes.Resync], Drain(user).Select(e => e.Event.EventType));
    }

    [Fact]
    public void Slow_connection_is_closed_instead_of_blocking()
    {
        using var admin = _hub.Connect(Admin, null);

        for (var i = 0; i < 6; i++)
            _bus.Publish(Notice($"n{i}"));

        Assert.Equal(4, Drain(admin).Count);
        Assert.True(admin.Reader.Completion.IsCompleted);
    }

    [Fact]
    public void Close_user_completes_only_their_streams()
    {
        using var user = _hub.Connect(User, null);
        using var admin = _hub.Connect(Admin, null);

        Assert.Equal(1, _hub.CloseUser(User.UserId));

        Assert.True(user.Reader.Completion.IsCompleted);
        Assert.False(admin.Reader.Completion.IsCompleted);
    }

    [Fact]
    public void Close_all_completes_every_stream()
    {
        using var user = _hub.Connect(User, null);
        using var admin = _hub.Connect(Admin, null);

        Assert.Equal(2, _hub.CloseAll());

        Assert.True(user.Reader.Completion.IsCompleted);
        Assert.True(admin.Reader.Completion.IsCompleted);
    }

    [Fact]
    public void Disposed_connection_is_removed()
    {
        var connection = _hub.Connect(User, null);
        Assert.Equal(1, _hub.ConnectionCount);

        connection.Dispose();

        Assert.Equal(0, _hub.ConnectionCount);
    }

    public void Dispose() => _hub.Dispose();
}

/// <summary>Empfänger je Event-Typ (ARCHITECTURE §7, Pflichttest je Typ §10).</summary>
public sealed class EventVisibilityTests
{
    private static readonly EventSubscriber Admin = new(Guid.CreateVersion7(), IsAdmin: true);
    private static readonly EventSubscriber User = new(Guid.CreateVersion7(), IsAdmin: false);
    private readonly FakeItemVisibilityCache _items = new();
    private readonly EventVisibility _visibility;

    public EventVisibilityTests() => _visibility = new EventVisibility(_items, NoClientEventRules.Instance);

    private sealed record Probe(string EventType) : IClientEvent
    {
        public object Data => new();
    }

    private sealed record ItemProbe(Guid LibraryId, Guid ItemId, int? EffectiveAgeRating) : IItemClientEvent
    {
        public string EventType => "item-probe";

        public object Data => new();
    }

    [Theory]
    [InlineData(ClientEventTypes.Notice, true, false)]
    [InlineData(ClientEventTypes.Job, true, false)]
    [InlineData(ClientEventTypes.ServerUpdated, true, true)]
    [InlineData(ClientEventTypes.Resync, true, true)]
    [InlineData("item-changed", false, false)]
    [InlineData(ClientEventTypes.Item, true, false)]
    [InlineData(ClientEventTypes.ItemMerged, true, false)]
    [InlineData(ClientEventTypes.ItemState, true, false)]
    [InlineData(ClientEventTypes.LibraryChanged, true, false)]
    [InlineData(ClientEventTypes.Session, true, false)]
    [InlineData(ClientEventTypes.Progress, true, false)]
    [InlineData(ClientEventTypes.ImportProgress, true, false)]
    [InlineData(ClientEventTypes.CleanupCandidate, true, false)]
    [InlineData(ClientEventTypes.CleanupRun, true, false)]
    [InlineData(ClientEventTypes.Channel, true, false)]
    [InlineData(ClientEventTypes.RequestChanged, true, false)]
    [InlineData(ClientEventTypes.SidebarOrder, true, false)]
    [InlineData(ClientEventTypes.HomeCarousel, true, false)]
    [InlineData(ClientEventTypes.UserLanguage, true, false)]
    [InlineData(ClientEventTypes.ThemeLanguage, true, false)]
    [InlineData(ClientEventTypes.Notification, true, false)]
    [InlineData(ClientEventTypes.NotificationPrefs, true, false)]
    [InlineData(ClientEventTypes.HomeShelves, true, false)]
    [InlineData(ClientEventTypes.UserBlocks, true, false)]
    public void Recipients_per_type(string type, bool admin, bool user)
    {
        Assert.Equal(admin, _visibility.CanSee(Admin, new Probe(type)));
        Assert.Equal(user, _visibility.CanSee(User, new Probe(type)));
    }

    [Fact]
    public void Every_known_type_has_a_rule()
    {
        var types = typeof(ClientEventTypes).GetFields().Select(f => (string)f.GetRawConstantValue()!);

        Assert.All(types, t => Assert.True(_visibility.CanSee(Admin, new Probe(t)), $"no rule for '{t}'"));
    }

    [Fact]
    public void Item_events_follow_the_library_access_from_the_cache()
    {
        var library = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        _items.Viewers[User.UserId] = new ItemViewer(User.UserId, false, new HashSet<Guid> { library }, null, UnratedPolicy.Hide);

        Assert.True(_visibility.CanSeeItem(User, new ItemProbe(library, Guid.CreateVersion7(), null)));
        Assert.False(_visibility.CanSeeItem(User, new ItemProbe(other, Guid.CreateVersion7(), null)));
        Assert.True(_visibility.CanSeeItem(Admin, new ItemProbe(other, Guid.CreateVersion7(), null)));
        // Unbekannter User (gelöscht, keine Sicht): niemand.
        Assert.False(_visibility.CanSeeItem(new EventSubscriber(Guid.CreateVersion7(), IsAdmin: false), new ItemProbe(library, Guid.CreateVersion7(), null)));
        // Ohne Regel im switch geht auch ein Item-Event an niemanden.
        Assert.False(_visibility.CanSee(User, new ItemProbe(library, Guid.CreateVersion7(), null)));
    }
}

/// <summary>Addon event types (ADDONS.md 3): no core rule, so the rule source decides; unregistered types reach nobody.</summary>
public sealed class AddonEventVisibilityTests
{
    private const string Registered = "org.example.full:ping";
    private const string Unregistered = "org.example.other:ping";

    private static readonly EventSubscriber Admin = new(Guid.CreateVersion7(), IsAdmin: true);
    private static readonly EventSubscriber Owner = new(Guid.CreateVersion7(), IsAdmin: false);
    private static readonly EventSubscriber Other = new(Guid.CreateVersion7(), IsAdmin: false);

    private sealed record AddonEvent(string EventType, Guid OwnerId) : IClientEvent
    {
        public object Data => System.Text.Json.JsonSerializer.SerializeToElement(new { ownerId = OwnerId, count = 3 });
    }

    private sealed class OwnerOnlyRules : IClientEventRuleSource
    {
        public bool CanSee(Guid userId, bool isAdmin, IClientEvent clientEvent) =>
            clientEvent is AddonEvent { EventType: Registered } e && e.OwnerId == userId;
    }

    [Fact]
    public void Without_a_rule_source_an_addon_type_reaches_nobody_not_even_admins()
    {
        var visibility = new EventVisibility(new FakeItemVisibilityCache(), NoClientEventRules.Instance);
        var clientEvent = new AddonEvent(Registered, Owner.UserId);

        Assert.False(visibility.CanSee(Admin, clientEvent));
        Assert.False(visibility.CanSee(Owner, clientEvent));
    }

    [Fact]
    public void The_rule_source_decides_for_its_type_and_an_unregistered_type_stays_invisible()
    {
        var visibility = new EventVisibility(new FakeItemVisibilityCache(), new OwnerOnlyRules());

        Assert.True(visibility.CanSee(Owner, new AddonEvent(Registered, Owner.UserId)));
        Assert.False(visibility.CanSee(Other, new AddonEvent(Registered, Owner.UserId)));
        Assert.False(visibility.CanSee(Admin, new AddonEvent(Registered, Owner.UserId)));
        Assert.False(visibility.CanSee(Owner, new AddonEvent(Unregistered, Owner.UserId)));
    }

    [Fact]
    public void Core_types_keep_their_own_rule_whatever_the_rule_source_says()
    {
        var visibility = new EventVisibility(new FakeItemVisibilityCache(), new AlwaysRules());

        Assert.False(visibility.CanSee(Owner, new AddonEvent(ClientEventTypes.Job, Owner.UserId)));
    }

    [Fact]
    public void An_addon_event_is_written_like_a_core_event()
    {
        var text = EventStreamEndpoints.Format(new OutgoingEvent("7", new AddonEvent(Registered, Guid.Empty)), new System.Text.Json.JsonSerializerOptions());

        Assert.Equal("id: 7\nevent: org.example.full:ping\ndata: {\"ownerId\":\"00000000-0000-0000-0000-000000000000\",\"count\":3}\n\n", text);
    }

    private sealed class AlwaysRules : IClientEventRuleSource
    {
        public bool CanSee(Guid userId, bool isAdmin, IClientEvent clientEvent) => true;
    }
}

public sealed class PlaybackEventVisibilityTests
{
    private static readonly EventSubscriber Admin = new(Guid.CreateVersion7(), IsAdmin: true);
    private static readonly EventSubscriber Owner = new(Guid.CreateVersion7(), IsAdmin: false);
    private static readonly EventSubscriber Other = new(Guid.CreateVersion7(), IsAdmin: false);
    private readonly EventVisibility _visibility = new(new FakeItemVisibilityCache(), NoClientEventRules.Instance);

    [Fact]
    public void Session_events_go_to_the_owner_and_admins()
    {
        var session = new SessionClientEvent(Owner.UserId, Guid.CreateVersion7(), Guid.CreateVersion7(), SessionState.Ended, SessionEndReason.Revoked);

        Assert.True(_visibility.CanSee(Owner, session));
        Assert.True(_visibility.CanSee(Admin, session));
        Assert.False(_visibility.CanSee(Other, session));
    }

    [Fact]
    public void Request_events_go_to_the_owner_and_admins()
    {
        var request = new RequestChangedClientEvent(Owner.UserId, Guid.CreateVersion7(), "sent");

        Assert.True(_visibility.CanSee(Owner, request));
        Assert.True(_visibility.CanSee(Admin, request));
        Assert.False(_visibility.CanSee(Other, request));
    }

    [Fact]
    public void Progress_events_go_only_to_the_owner()
    {
        var progress = new ProgressClientEvent(Owner.UserId, Guid.CreateVersion7(), Guid.CreateVersion7(), 42, Paused: false);

        Assert.True(_visibility.CanSee(Owner, progress));
        Assert.False(_visibility.CanSee(Admin, progress));
        Assert.False(_visibility.CanSee(Other, progress));
    }

    [Fact]
    public void Progress_event_carries_watched()
    {
        var progress = new ProgressClientEvent(Owner.UserId, Guid.CreateVersion7(), Guid.CreateVersion7(), 42, Paused: true, Watched: true);

        var data = System.Text.Json.JsonSerializer.SerializeToElement(progress.Data);
        Assert.True(data.GetProperty("watched").GetBoolean());
        Assert.True(data.GetProperty("paused").GetBoolean());
    }
}

public sealed class ItemEventVisibilityTests
{
    private static readonly EventSubscriber Admin = new(Guid.CreateVersion7(), IsAdmin: true);
    private static readonly EventSubscriber User = new(Guid.CreateVersion7(), IsAdmin: false);
    private readonly FakeItemVisibilityCache _items = new();
    private readonly EventVisibility _visibility;

    public ItemEventVisibilityTests() => _visibility = new EventVisibility(_items, NoClientEventRules.Instance);

    [Fact]
    public void Item_and_merged_events_follow_access_and_age_rating()
    {
        var library = Guid.CreateVersion7();
        _items.Viewers[User.UserId] = new ItemViewer(User.UserId, false, new HashSet<Guid> { library }, 12, UnratedPolicy.Hide);

        Assert.True(_visibility.CanSee(User, new ItemChangedEvent(library, Guid.CreateVersion7(), 12)));
        Assert.False(_visibility.CanSee(User, new ItemChangedEvent(library, Guid.CreateVersion7(), 16)));
        Assert.False(_visibility.CanSee(User, new ItemChangedEvent(library, Guid.CreateVersion7(), null)));
        Assert.False(_visibility.CanSee(User, new ItemChangedEvent(Guid.CreateVersion7(), Guid.CreateVersion7(), 0)));
        Assert.True(_visibility.CanSee(User, new ItemMergedEvent(library, Guid.CreateVersion7(), Guid.CreateVersion7(), 6)));
        Assert.False(_visibility.CanSee(User, new ItemMergedEvent(library, Guid.CreateVersion7(), Guid.CreateVersion7(), 18)));
        Assert.True(_visibility.CanSee(Admin, new ItemChangedEvent(Guid.CreateVersion7(), Guid.CreateVersion7(), 18)));
    }

    [Fact]
    public void Library_changed_for_one_user_goes_only_to_that_user_with_access()
    {
        var library = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        _items.Viewers[User.UserId] = new ItemViewer(User.UserId, false, new HashSet<Guid> { library }, null, UnratedPolicy.Show);
        _items.Viewers[other] = new ItemViewer(other, false, new HashSet<Guid> { library }, null, UnratedPolicy.Show);

        Assert.True(_visibility.CanSee(User, new LibraryChangedEvent(library, User.UserId)));
        Assert.False(_visibility.CanSee(User with { UserId = other }, new LibraryChangedEvent(library, User.UserId)));
        Assert.False(_visibility.CanSee(Admin, new LibraryChangedEvent(library, User.UserId)));
        Assert.True(_visibility.CanSee(Admin, new LibraryChangedEvent(library, Admin.UserId)));
        Assert.False(_visibility.CanSee(User, new LibraryChangedEvent(Guid.CreateVersion7(), User.UserId)));
    }

    [Fact]
    public void Library_changed_needs_access_and_item_state_goes_only_to_its_user()
    {
        var library = Guid.CreateVersion7();
        _items.Viewers[User.UserId] = new ItemViewer(User.UserId, false, new HashSet<Guid> { library }, null, UnratedPolicy.Show);

        Assert.True(_visibility.CanSee(User, new LibraryChangedEvent(library)));
        Assert.False(_visibility.CanSee(User, new LibraryChangedEvent(Guid.CreateVersion7())));
        Assert.True(_visibility.CanSee(Admin, new LibraryChangedEvent(Guid.CreateVersion7())));
        Assert.True(_visibility.CanSee(User, new ItemStateChangedEvent(User.UserId, [Guid.CreateVersion7()])));
        // Fremder Status: auch Admins sehen ihn nicht.
        Assert.False(_visibility.CanSee(Admin, new ItemStateChangedEvent(User.UserId, [Guid.CreateVersion7()])));
        Assert.False(_visibility.CanSee(User, new ItemStateChangedEvent(Guid.CreateVersion7(), [Guid.CreateVersion7()])));
    }

    [Fact]
    public void The_sidebar_order_goes_only_to_its_user_not_to_admins()
    {
        Assert.True(_visibility.CanSee(User, new SidebarOrderChangedEvent(User.UserId, ["home"])));
        Assert.False(_visibility.CanSee(Admin, new SidebarOrderChangedEvent(User.UserId, ["home"])));
        Assert.False(_visibility.CanSee(User, new SidebarOrderChangedEvent(Guid.CreateVersion7(), ["home"])));
    }

    [Fact]
    public void The_home_carousel_choice_goes_only_to_its_user_not_to_admins()
    {
        Assert.True(_visibility.CanSee(User, new HomeCarouselChangedEvent(User.UserId, "random", [])));
        Assert.False(_visibility.CanSee(Admin, new HomeCarouselChangedEvent(User.UserId, "random", [])));
        Assert.False(_visibility.CanSee(User, new HomeCarouselChangedEvent(Guid.CreateVersion7(), "newest", [])));
    }

    [Fact]
    public void The_user_language_goes_only_to_its_user_not_to_admins()
    {
        Assert.True(_visibility.CanSee(User, new UserLanguageChangedEvent(User.UserId, "de", "de")));
        Assert.False(_visibility.CanSee(Admin, new UserLanguageChangedEvent(User.UserId, "de", "de")));
        Assert.False(_visibility.CanSee(User, new UserLanguageChangedEvent(Guid.CreateVersion7(), null, "en")));
    }

    [Fact]
    public void The_home_shelves_go_only_to_their_user_not_to_admins()
    {
        Assert.True(_visibility.CanSee(User, new HomeShelvesChangedEvent(User.UserId, [new("featured", false)])));
        Assert.False(_visibility.CanSee(Admin, new HomeShelvesChangedEvent(User.UserId, [new("featured", false)])));
        Assert.False(_visibility.CanSee(User, new HomeShelvesChangedEvent(Guid.CreateVersion7(), [])));
    }

    [Fact]
    public void The_theme_option_goes_only_to_its_user_not_to_admins()
    {
        Assert.True(_visibility.CanSee(User, new ThemeLanguageChangedEvent(User.UserId, true)));
        Assert.False(_visibility.CanSee(Admin, new ThemeLanguageChangedEvent(User.UserId, true)));
        Assert.False(_visibility.CanSee(User, new ThemeLanguageChangedEvent(Guid.CreateVersion7(), false)));
    }

    [Fact]
    public void A_notification_goes_only_to_its_user_not_to_admins()
    {
        Assert.True(_visibility.CanSee(User, new NotificationClientEvent(User.UserId, NotificationClientEvent.Created, Guid.CreateVersion7())));
        Assert.False(_visibility.CanSee(Admin, new NotificationClientEvent(User.UserId, NotificationClientEvent.Created, Guid.CreateVersion7())));
        Assert.False(_visibility.CanSee(User, new NotificationClientEvent(Guid.CreateVersion7(), NotificationClientEvent.ReadAll, null)));
    }

    [Fact]
    public void The_notification_switches_go_only_to_their_user_not_to_admins()
    {
        Assert.True(_visibility.CanSee(User, new NotificationPrefsClientEvent(User.UserId, ["episode-aired"])));
        Assert.False(_visibility.CanSee(Admin, new NotificationPrefsClientEvent(User.UserId, [])));
        Assert.False(_visibility.CanSee(User, new NotificationPrefsClientEvent(Guid.CreateVersion7(), [])));
    }

    [Fact]
    public void A_block_change_goes_only_to_the_blocker_not_to_admins_or_the_blocked_user()
    {
        var blocked = Guid.CreateVersion7();
        Assert.True(_visibility.CanSee(User, new UserBlocksChangedEvent(User.UserId, blocked, true)));
        Assert.False(_visibility.CanSee(Admin, new UserBlocksChangedEvent(User.UserId, blocked, true)));
        Assert.False(_visibility.CanSee(User, new UserBlocksChangedEvent(Guid.CreateVersion7(), User.UserId, true)));
    }
}

public sealed class CleanupEventVisibilityTests
{
    private static readonly EventSubscriber Admin = new(Guid.CreateVersion7(), IsAdmin: true);
    private static readonly EventSubscriber User = new(Guid.CreateVersion7(), IsAdmin: false);
    private readonly FakeItemVisibilityCache _items = new();
    private readonly EventVisibility _visibility;

    public CleanupEventVisibilityTests() => _visibility = new EventVisibility(_items, NoClientEventRules.Instance);

    [Fact]
    public void Candidate_events_follow_item_access_and_carry_no_user()
    {
        var library = Guid.CreateVersion7();
        _items.Viewers[User.UserId] = new ItemViewer(User.UserId, false, new HashSet<Guid> { library }, 12, UnratedPolicy.Hide);
        var deleteAt = DateTimeOffset.UnixEpoch;

        Assert.True(_visibility.CanSee(User, new CleanupCandidateClientEvent(library, Guid.CreateVersion7(), 12, CleanupCandidateState.Pending, deleteAt)));
        Assert.False(_visibility.CanSee(User, new CleanupCandidateClientEvent(library, Guid.CreateVersion7(), 16, CleanupCandidateState.Pending, deleteAt)));
        Assert.False(_visibility.CanSee(User, new CleanupCandidateClientEvent(Guid.CreateVersion7(), Guid.CreateVersion7(), 0, CleanupCandidateState.Kept, null)));
        Assert.True(_visibility.CanSee(Admin, new CleanupCandidateClientEvent(Guid.CreateVersion7(), Guid.CreateVersion7(), 18, CleanupCandidateState.Deleted, null)));

        var data = System.Text.Json.JsonSerializer.SerializeToElement(
            new CleanupCandidateClientEvent(library, Guid.CreateVersion7(), 12, CleanupCandidateState.Pending, deleteAt).Data);
        Assert.Equal(["itemId", "libraryId", "state", "deleteAt"], data.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void Run_events_go_only_to_admins()
    {
        var run = new CleanupRunClientEvent(Guid.CreateVersion7(), Guid.CreateVersion7(), CleanupRunState.Paused, CleanupPausedReason.Limits, 3, 42);

        Assert.True(_visibility.CanSee(Admin, run));
        Assert.False(_visibility.CanSee(User, run));
    }
}

/// <summary>Recipients of the client event <c>channel</c> (LIVE_TV "Job, lock and event", D136).</summary>
public sealed class ChannelEventVisibilityTests
{
    private static readonly EventSubscriber Admin = new(Guid.CreateVersion7(), IsAdmin: true);
    private static readonly EventSubscriber Owner = new(Guid.CreateVersion7(), IsAdmin: false);
    private static readonly EventSubscriber Member = new(Guid.CreateVersion7(), IsAdmin: false);
    private static readonly EventSubscriber Stranger = new(Guid.CreateVersion7(), IsAdmin: false);
    private static readonly Guid Movies = Guid.CreateVersion7();
    private static readonly Guid Shows = Guid.CreateVersion7();
    private readonly FakeItemVisibilityCache _items = new();
    private readonly EventVisibility _visibility;

    public ChannelEventVisibilityTests()
    {
        _visibility = new EventVisibility(_items, NoClientEventRules.Instance);
        foreach (var user in new[] { Owner, Member, Stranger })
            _items.Viewers[user.UserId] = new ItemViewer(user.UserId, false, new HashSet<Guid> { Movies }, null, UnratedPolicy.Show);
        _items.Viewers[Admin.UserId] = ItemViewer.Admin(Admin.UserId);
    }

    private static ChannelAudience Audience(ChannelVisibility visibility, int? rating = null, bool unrated = false, bool stale = false,
        params Guid[] libraries) =>
        new(Owner.UserId, visibility, new HashSet<Guid> { Member.UserId }, rating, unrated, stale,
            new HashSet<Guid>(libraries.Length == 0 ? [Movies] : libraries));

    private static ChannelClientEvent Updated(ChannelAudience? audience) => new(Guid.CreateVersion7(), ChannelChange.Updated, audience);

    private bool Sees(EventSubscriber subscriber, ChannelClientEvent clientEvent) => _visibility.CanSee(subscriber, clientEvent);

    [Fact]
    public void Private_channel_goes_to_owner_and_admins_only()
    {
        var clientEvent = Updated(Audience(ChannelVisibility.Private));

        Assert.True(Sees(Owner, clientEvent));
        Assert.True(Sees(Admin, clientEvent));
        Assert.False(Sees(Member, clientEvent));
        Assert.False(Sees(Stranger, clientEvent));
    }

    [Fact]
    public void All_users_channel_goes_to_every_user_with_access()
    {
        var clientEvent = new ChannelClientEvent(Guid.CreateVersion7(), ChannelChange.Programs, Audience(ChannelVisibility.AllUsers));

        Assert.True(Sees(Stranger, clientEvent));
        Assert.True(Sees(Member, clientEvent));
    }

    [Fact]
    public void Selected_channel_goes_to_members_not_to_others()
    {
        var clientEvent = Updated(Audience(ChannelVisibility.Selected));

        Assert.True(Sees(Member, clientEvent));
        Assert.False(Sees(Stranger, clientEvent));
    }

    [Fact]
    public void Max_age_and_unrated_policy_of_the_viewer_apply()
    {
        _items.Viewers[Stranger.UserId] = new ItemViewer(Stranger.UserId, false, new HashSet<Guid> { Movies }, 12, UnratedPolicy.Hide);

        Assert.True(Sees(Stranger, Updated(Audience(ChannelVisibility.AllUsers, rating: 12))));
        Assert.False(Sees(Stranger, Updated(Audience(ChannelVisibility.AllUsers, rating: 16))));
        Assert.False(Sees(Stranger, Updated(Audience(ChannelVisibility.AllUsers, rating: 6, unrated: true))));
        Assert.True(Sees(Admin, Updated(Audience(ChannelVisibility.AllUsers, rating: 18, unrated: true))));
    }

    [Fact]
    public void A_missing_non_clip_library_hides_the_channel()
    {
        var clientEvent = Updated(Audience(ChannelVisibility.AllUsers, libraries: [Movies, Shows]));

        Assert.False(Sees(Stranger, clientEvent));
        Assert.True(Sees(Owner, clientEvent));
    }

    [Fact]
    public void A_stale_rating_shows_the_channel_to_owner_and_admins_only()
    {
        var clientEvent = Updated(Audience(ChannelVisibility.AllUsers, stale: true));

        Assert.True(Sees(Owner, clientEvent));
        Assert.True(Sees(Admin, clientEvent));
        Assert.False(Sees(Stranger, clientEvent));
    }

    [Fact]
    public void Removed_goes_to_who_saw_it_before_and_no_longer_does()
    {
        var before = Audience(ChannelVisibility.AllUsers);
        var after = Audience(ChannelVisibility.Selected);
        var narrowed = new ChannelClientEvent(Guid.CreateVersion7(), ChannelChange.Removed, after, before);

        Assert.True(Sees(Stranger, narrowed));
        Assert.False(Sees(Member, narrowed));
        Assert.False(Sees(Owner, narrowed));
        Assert.False(Sees(Admin, narrowed));

        var deleted = new ChannelClientEvent(Guid.CreateVersion7(), ChannelChange.Removed, null, before);
        Assert.True(Sees(Member, deleted));
        Assert.True(Sees(Owner, deleted));
        Assert.True(Sees(Admin, deleted));

        var never = new ChannelClientEvent(Guid.CreateVersion7(), ChannelChange.Removed, null, Audience(ChannelVisibility.Private));
        Assert.False(Sees(Stranger, never));
    }

    [Fact]
    public void Without_audience_or_viewer_nobody_but_admins_gets_it()
    {
        Assert.False(Sees(Owner, Updated(null)));
        Assert.True(Sees(Admin, Updated(null)));
        Assert.False(Sees(new EventSubscriber(Guid.CreateVersion7(), IsAdmin: false), Updated(Audience(ChannelVisibility.AllUsers))));
    }
}

/// <summary>Sicht je User von Hand gesetzt, ohne DB.</summary>
internal sealed class FakeItemVisibilityCache : IItemVisibilityCache
{
    public Dictionary<Guid, ItemViewer> Viewers { get; } = [];

    public ValueTask<ItemViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken) => ValueTask.FromResult(GetViewer(userId));

    public ItemViewer? GetViewer(Guid userId) => Viewers.GetValueOrDefault(userId);

    public ValueTask<bool> CanSeeItemAsync(Guid userId, Guid itemId, CancellationToken cancellationToken) => ValueTask.FromResult(false);

    public void InvalidateUser(Guid userId) => Viewers.Remove(userId);

    public void InvalidateItems(IReadOnlyCollection<Guid> itemIds)
    {
    }

    public void InvalidateAll() => Viewers.Clear();
}

public sealed class InProcessEventBusTests
{
    private sealed record Ping(int N) : IDomainEvent;

    [Fact]
    public void Failing_handler_does_not_stop_the_others()
    {
        var bus = new InProcessEventBus(NullLogger<InProcessEventBus>.Instance);
        var received = new List<int>();
        using var failing = bus.Subscribe<Ping>(_ => throw new InvalidOperationException("boom"));
        using var ok = bus.Subscribe<Ping>(p => received.Add(p.N));

        bus.Publish(new Ping(1));

        Assert.Equal([1], received);
    }

    [Fact]
    public void Unsubscribe_stops_delivery()
    {
        var bus = new InProcessEventBus(NullLogger<InProcessEventBus>.Instance);
        var count = 0;
        var subscription = bus.Subscribe<Ping>(_ => count++);
        bus.Publish(new Ping(1));

        subscription.Dispose();
        bus.Publish(new Ping(2));

        Assert.Equal(1, count);
    }

    [Fact]
    public void Handlers_get_subtypes_only_when_subscribed_to_them()
    {
        var bus = new InProcessEventBus(NullLogger<InProcessEventBus>.Instance);
        var all = 0;
        var clientOnly = 0;
        using var a = bus.Subscribe<IDomainEvent>(_ => all++);
        using var c = bus.Subscribe<IClientEvent>(_ => clientOnly++);

        bus.Publish(new Ping(1));

        Assert.Equal(1, all);
        Assert.Equal(0, clientOnly);
    }
}
