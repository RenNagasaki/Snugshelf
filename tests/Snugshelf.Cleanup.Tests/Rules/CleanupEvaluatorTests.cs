using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using static Snugshelf.Cleanup.Tests.Rules.RuleFixtures;

namespace Snugshelf.Cleanup.Tests.Rules;

/// <summary>
/// Reine Auswertung (DELETION_RULES §Tests zur Auswertung, D19, D27, D30): jeder Fall prüft Treffer, Begründung und, wo es
/// um die Zählmenge geht, auf wen das Item wartet.
/// </summary>
public sealed class CleanupEvaluatorTests
{
    private static readonly CleanupConditionNode AllWatched = And(WatchedBy("allUsers"));

    [Fact]
    public void Empty_count_set_makes_all_users_false_not_trivially_true()
    {
        var film = Movie();
        var verdict = Evaluate(Rule(), AllWatched, Unit(film), users: []);
        Assert.False(verdict.Matched);
        Assert.Empty(verdict.WaitingFor);

        // Auch "noUser" und "anyUser" sind mit leerer Menge falsch: niemand zählt, also keine Aussage über Historie.
        Assert.False(Evaluate(Rule(), And(WatchedBy("noUser")), Unit(film), users: []).Matched);
    }

    [Fact]
    public void All_users_matches_when_every_counted_user_watched_and_names_the_field()
    {
        var film = Movie();
        var anna = User("anna");
        var ben = User("ben");
        var verdict = Evaluate(Rule(), AllWatched, Unit(film), [anna, ben], States((film, anna, Seen(3)), (film, ben, Seen(5))));
        Assert.True(verdict.Matched);
        Assert.Equal([CleanupConditionFields.WatchedBy], verdict.Reasons);
        Assert.Empty(verdict.WaitingFor);

        var missing = Evaluate(Rule(), AllWatched, Unit(film), [anna, ben], States((film, anna, Seen(3))));
        Assert.False(missing.Matched);
        Assert.Equal([ben.Facts.Id], missing.WaitingFor);
    }

    [Fact]
    public void Plex_only_user_in_parallel_mode_counts_and_blocks_all_users()
    {
        var film = Movie();
        var anna = User("anna");
        var plexOnly = User("plex", activeDaysAgo: null);
        var parallel = new Dictionary<Guid, IReadOnlySet<Guid>> { [Lib] = new HashSet<Guid> { plexOnly.Facts.Id } };

        var verdict = Evaluate(Rule(), AllWatched, Unit(film), [anna, plexOnly], States((film, anna, Seen(3))), parallel: parallel);
        Assert.False(verdict.Matched);
        Assert.Equal([plexOnly.Facts.Id], verdict.WaitingFor);

        // Ohne Zuordnung fiele er nach ActiveUserDays heraus und der Film träfe.
        Assert.True(Evaluate(Rule(), AllWatched, Unit(film), [anna, plexOnly], States((film, anna, Seen(3)))).Matched);
    }

    [Fact]
    public void Token_refresh_without_login_for_120_days_counts_as_active()
    {
        var film = Movie();
        var anna = User("anna");
        // LastActivityAt kommt auch aus dem Token-Refresh: gestern, obwohl der letzte Login 120 Tage her ist.
        var refresher = User("refresher", activeDaysAgo: 1);
        var verdict = Evaluate(Rule(), AllWatched, Unit(film), [anna, refresher], States((film, anna, Seen(3))));
        Assert.False(verdict.Matched);
        Assert.Equal([refresher.Facts.Id], verdict.WaitingFor);

        var gone = User("gone", activeDaysAgo: 120);
        Assert.True(Evaluate(Rule(), AllWatched, Unit(film), [anna, gone], States((film, anna, Seen(3)))).Matched);
    }

    [Fact]
    public void Guests_do_not_count_with_exclude_guests_and_count_without()
    {
        var film = Movie();
        var anna = User("anna");
        var guest = User("guest", guest: true);
        var states = States((film, anna, Seen(3)));
        Assert.True(Evaluate(Rule(excludeGuests: true), AllWatched, Unit(film), [anna, guest], states).Matched);

        var counted = Evaluate(Rule(excludeGuests: false), AllWatched, Unit(film), [anna, guest], states);
        Assert.False(counted.Matched);
        Assert.Equal([guest.Facts.Id], counted.WaitingFor);
    }

    [Fact]
    public void Disabled_user_with_parallel_mapping_never_counts()
    {
        var film = Movie();
        var anna = User("anna");
        var disabled = User("disabled", disabled: true);
        var parallel = new Dictionary<Guid, IReadOnlySet<Guid>> { [Lib] = new HashSet<Guid> { disabled.Facts.Id } };
        var verdict = Evaluate(Rule(), AllWatched, Unit(film), [anna, disabled], States((film, anna, Seen(3))), parallel: parallel);
        Assert.True(verdict.Matched);
        Assert.Empty(verdict.WaitingFor);
    }

    [Fact]
    public void Exclude_applies_before_the_parallel_mode_rule()
    {
        var film = Movie();
        var anna = User("anna");
        var plex = User("plex", activeDaysAgo: null);
        var rule = Rule();
        var parallel = new Dictionary<Guid, IReadOnlySet<Guid>> { [Lib] = new HashSet<Guid> { plex.Facts.Id } };
        var verdict = Evaluate(rule, AllWatched, Unit(film), [anna, plex], States((film, anna, Seen(3))),
            ruleUsers: [new CleanupRuleUser { RuleId = rule.Id, UserId = plex.Facts.Id, Mode = CleanupRuleUserMode.Exclude }], parallel: parallel);
        Assert.True(verdict.Matched);
    }

    [Fact]
    public void Watched_before_reactivation_does_not_count()
    {
        var film = Movie(reactivated: Now.AddDays(-10));
        var anna = User("anna");
        var verdict = Evaluate(Rule(), AllWatched, Unit(film), [anna], States((film, anna, Seen(20))));
        Assert.False(verdict.Matched);
        Assert.Equal([anna.Facts.Id], verdict.WaitingFor);

        // Danach erneut gesehen: zählt.
        Assert.True(Evaluate(Rule(), AllWatched, Unit(film), [anna], States((film, anna, Seen(5)))).Matched);
    }

    [Fact]
    public void Reactivated_film_matches_never_watched_plus_30_days_only_30_days_after_reactivation()
    {
        var conditions = And(WatchedBy("noUser"), Leaf(CleanupConditionFields.AddedDaysAgo, CleanupConditionOps.Greater, 30));
        var film = Movie(added: Now.AddDays(-400), reactivated: Now.AddDays(-20));
        var anna = User("anna");
        // Vor der Löschung gesehen, *arr hat neu geladen: Gesehen und Hinzugefügt zählen erst ab ReactivatedAt.
        var states = States((film, anna, Seen(300)));
        Assert.False(Evaluate(Rule(), conditions, Unit(film), [anna], states).Matched);

        var later = Evaluate(Rule(), conditions, Unit(film), [anna], states, now: Now.AddDays(11));
        Assert.True(later.Matched);
        Assert.Equal([CleanupConditionFields.WatchedBy, CleanupConditionFields.AddedDaysAgo], later.Reasons);
    }

    [Fact]
    public void Play_count_after_reactivation_counts_only_later_events()
    {
        var film = Movie(reactivated: Now.AddDays(-10));
        var anna = User("anna");
        var conditions = And(Leaf(CleanupConditionFields.PlayCount, CleanupConditionOps.Less, 1));
        var states = States((film, anna, new CleanupUserState(PlayCount: 5, LastPlayedAt: Now.AddDays(-50), PlaysAfterReactivation: 0)));
        Assert.True(Evaluate(Rule(), conditions, Unit(film), [anna], states).Matched);
        var replayed = States((film, anna, new CleanupUserState(PlayCount: 6, LastPlayedAt: Now.AddDays(-2), PlaysAfterReactivation: 1)));
        Assert.False(Evaluate(Rule(), conditions, Unit(film), [anna], replayed).Matched);
    }

    [Fact]
    public void Watched_days_ago_counts_from_the_last_user_who_finished()
    {
        var conditions = And(WatchedBy("allUsers"), Leaf(CleanupConditionFields.WatchedDaysAgo, CleanupConditionOps.Greater, 14));
        var film = Movie();
        var anna = User("anna");
        var ben = User("ben");
        // Anna vor 40 Tagen, Ben vor 10: der späteste zählt, also erst 4 Tage später ein Treffer.
        var states = States((film, anna, Seen(40)), (film, ben, Seen(10)));
        Assert.False(Evaluate(Rule(), conditions, Unit(film), [anna, ben], states).Matched);
        var later = Evaluate(Rule(), conditions, Unit(film), [anna, ben], states, now: Now.AddDays(5));
        Assert.True(later.Matched);
        Assert.Equal([CleanupConditionFields.WatchedBy, CleanupConditionFields.WatchedDaysAgo], later.Reasons);
    }

    [Fact]
    public void Child_account_does_not_block_an_adult_film_and_is_not_waited_for()
    {
        var film = Movie(age: 18);
        var anna = User("anna");
        var kid = User("kid", maxAge: 12);
        var verdict = Evaluate(Rule(), AllWatched, Unit(film), [anna, kid], States((film, anna, Seen(3))));
        Assert.True(verdict.Matched);
        Assert.Empty(verdict.WaitingFor);

        // Einen FSK-12-Film sieht das Kind, also wartet er auf es.
        var family = Movie(age: 12);
        var waiting = Evaluate(Rule(), AllWatched, Unit(family), [anna, kid], States((family, anna, Seen(3))));
        Assert.False(waiting.Matched);
        Assert.Equal([kid.Facts.Id], waiting.WaitingFor);
    }

    [Fact]
    public void Show_with_an_episode_above_the_child_age_counts_as_watched_by_the_child()
    {
        var show = new CleanupItemSnapshot(Guid.CreateVersion7(), Lib, TestKinds.Show, "Serie", Now.AddDays(-400), EffectiveAgeRating: 12);
        var e1 = Episode("E1", 12);
        var e2 = Episode("E2", 16);
        var e3 = Episode("E3", 12);
        var unit = new CleanupUnit(show, [e1, e2, e3]);
        var anna = User("anna");
        var kid = User("kid", maxAge: 12);
        var states = States((e1, anna, Seen(5)), (e2, anna, Seen(5)), (e3, anna, Seen(5)), (e1, kid, Seen(4)), (e3, kid, Seen(4)));
        var verdict = Evaluate(Rule(CleanupScope.Show), AllWatched, unit, [anna, kid], states);
        Assert.True(verdict.Matched);
        Assert.Empty(verdict.WaitingFor);

        // Fehlt Anna eine Episode, wartet die Serie nur auf sie.
        states.Remove((e2.Id, anna.Facts.Id));
        Assert.Equal([anna.Facts.Id], Evaluate(Rule(CleanupScope.Show), AllWatched, unit, [anna, kid], states).WaitingFor);
    }

    [Fact]
    public void User_who_sees_no_episode_drops_out_of_the_show()
    {
        var show = new CleanupItemSnapshot(Guid.CreateVersion7(), Lib, TestKinds.Show, "Serie", Now.AddDays(-400), EffectiveAgeRating: 6);
        var e1 = Episode("E1", 18);
        var anna = User("anna");
        var kid = User("kid", maxAge: 12);
        var verdict = Evaluate(Rule(CleanupScope.Show), AllWatched, new CleanupUnit(show, [e1]), [anna, kid], States((e1, anna, Seen(5))));
        Assert.True(verdict.Matched);
        Assert.Empty(verdict.WaitingFor);
    }

    [Fact]
    public void Include_user_without_access_to_the_item_library_does_not_count()
    {
        var other = Guid.CreateVersion7();
        var film = Movie(library: other);
        var anna = User("anna", libraries: [Lib, other]);
        var outsider = User("outsider", libraries: [Lib]);
        var rule = Rule();
        var include = new CleanupRuleUser { RuleId = rule.Id, UserId = outsider.Facts.Id, Mode = CleanupRuleUserMode.Include };
        var verdict = Evaluate(rule, AllWatched, Unit(film), [anna, outsider], States((film, anna, Seen(3))), ruleUsers: [include],
            ruleLibraries: [Lib, other]);
        Assert.True(verdict.Matched);

        // In ihrer eigenen Bibliothek zählt sie.
        var own = Movie();
        Assert.Equal([outsider.Facts.Id],
            Evaluate(rule, AllWatched, Unit(own), [anna, outsider], States((own, anna, Seen(3))), ruleUsers: [include], ruleLibraries: [Lib, other]).WaitingFor);
    }

    [Fact]
    public void Include_user_inactive_for_200_days_who_has_not_watched_blocks_all_users()
    {
        var film = Movie();
        var anna = User("anna");
        var sleeper = User("sleeper", activeDaysAgo: 200);
        var rule = Rule();
        var verdict = Evaluate(rule, AllWatched, Unit(film), [anna, sleeper], States((film, anna, Seen(3))),
            ruleUsers: [new CleanupRuleUser { RuleId = rule.Id, UserId = sleeper.Facts.Id, Mode = CleanupRuleUserMode.Include }]);
        Assert.False(verdict.Matched);
        Assert.Equal([sleeper.Facts.Id], verdict.WaitingFor);
    }

    [Fact]
    public void Disabled_include_user_does_not_count()
    {
        var film = Movie();
        var anna = User("anna");
        var disabled = User("disabled", disabled: true);
        var rule = Rule();
        var verdict = Evaluate(rule, AllWatched, Unit(film), [anna, disabled], States((film, anna, Seen(3))),
            ruleUsers: [new CleanupRuleUser { RuleId = rule.Id, UserId = disabled.Facts.Id, Mode = CleanupRuleUserMode.Include }]);
        Assert.True(verdict.Matched);
    }

    [Fact]
    public void Include_guest_counts_despite_exclude_guests()
    {
        var film = Movie();
        var anna = User("anna");
        var guest = User("guest", guest: true);
        var rule = Rule(excludeGuests: true);
        var verdict = Evaluate(rule, AllWatched, Unit(film), [anna, guest], States((film, anna, Seen(3))),
            ruleUsers: [new CleanupRuleUser { RuleId = rule.Id, UserId = guest.Facts.Id, Mode = CleanupRuleUserMode.Include }]);
        Assert.False(verdict.Matched);
        Assert.Equal([guest.Facts.Id], verdict.WaitingFor);
    }

    [Fact]
    public void Explicit_selection_ignores_activity_and_other_users()
    {
        var film = Movie();
        var anna = User("anna");
        var sleeper = User("sleeper", activeDaysAgo: 500);
        var rule = Rule(set: CleanupUserSet.Explicit);
        var verdict = Evaluate(rule, AllWatched, Unit(film), [anna, sleeper], States((film, sleeper, Seen(3))),
            ruleUsers: [new CleanupRuleUser { RuleId = rule.Id, UserId = sleeper.Facts.Id, Mode = CleanupRuleUserMode.Include }]);
        Assert.True(verdict.Matched);
    }

    [Fact]
    public void Item_visible_to_nobody_in_the_count_set_does_not_match_all_users()
    {
        var film = Movie(age: 18);
        var kid = User("kid", maxAge: 12);
        var teen = User("teen", maxAge: 16);
        var verdict = Evaluate(Rule(), AllWatched, Unit(film), [kid, teen]);
        Assert.False(verdict.Matched);
        Assert.Empty(verdict.WaitingFor);
    }

    [Fact]
    public void Keep_marks_hold_a_matching_item_also_a_locked_one()
    {
        var film = Movie();
        var anna = User("anna");
        var states = States((film, anna, Seen(3)));
        var admin = Guid.CreateVersion7();
        var verdict = Evaluate(Rule(), AllWatched, Unit(film), [anna], states, keep: new CleanupKeep(true, [admin]));
        Assert.False(verdict.Matched);
        Assert.True(verdict.ConditionsMet);
        Assert.Equal(CleanupHoldReasons.Keep, verdict.Held);
        Assert.Equal([admin], verdict.Keep!.UserIds);
    }

    [Fact]
    public void Active_playback_and_continuing_series_hold_the_item()
    {
        var film = Movie();
        var anna = User("anna");
        var states = States((film, anna, Seen(3)));
        Assert.Equal(CleanupHoldReasons.ActivePlayback, Evaluate(Rule(), AllWatched, Unit(film), [anna], states, activePlayback: true).Held);

        var show = new CleanupItemSnapshot(Guid.CreateVersion7(), Lib, TestKinds.Show, "Serie", Now.AddDays(-400), SeriesStatus: SeriesStatus.Continuing);
        var episode = Episode("E1");
        var unit = new CleanupUnit(episode, [episode], [show]);
        var rule = Rule(CleanupScope.Episode);
        rule.ExcludeContinuing = true;
        var verdict = Evaluate(rule, AllWatched, unit, [anna], States((episode, anna, Seen(3))));
        Assert.Equal(CleanupHoldReasons.Continuing, verdict.Held);
        rule.ExcludeContinuing = false;
        Assert.True(Evaluate(rule, AllWatched, unit, [anna], States((episode, anna, Seen(3)))).Matched);
    }

    [Fact]
    public void Unreachable_arr_is_unknown_and_never_matches_even_in_an_or()
    {
        var film = Movie();
        var conditions = Or(Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, false),
            Leaf(CleanupConditionFields.AddedDaysAgo, CleanupConditionOps.Less, 1));
        var unknown = Evaluate(Rule(), conditions, Unit(film), [], arr: CleanupArrState.Unknown);
        Assert.False(unknown.Matched);
        Assert.True(unknown.Unknown);
        Assert.Equal([CleanupErrors.ArrUnavailable], unknown.Reasons);

        var known = Evaluate(Rule(), conditions, Unit(film), [], arr: CleanupArrState.Of(false));
        Assert.True(known.Matched);
        Assert.Equal([CleanupConditionFields.ManagerMonitored], known.Reasons);
        Assert.False(Evaluate(Rule(), conditions, Unit(film), [], arr: CleanupArrState.Of(true)).Matched);

        // Ein wahrer Zweig trägt das "or" trotz unbekanntem Nachbarn.
        var recent = Movie(added: Now.AddHours(-2));
        Assert.True(Evaluate(Rule(), conditions, Unit(recent), [], arr: CleanupArrState.Unknown).Matched);
    }

    [Fact]
    public void Disk_free_trigger_matches_only_below_the_limit_and_unmeasurable_is_unknown()
    {
        var folder = Guid.CreateVersion7();
        var version = new CleanupVersionSnapshot(Guid.CreateVersion7(), Guid.Empty, 5_000_000_000, 1920, 1080, null, [folder]);
        var film = Movie() with { Versions = [version] };
        var conditions = And(Leaf(CleanupConditionFields.DiskFreePercent, CleanupConditionOps.Less, 10));
        Assert.True(Evaluate(Rule(), conditions, Unit(film), [], free: new Dictionary<Guid, double?> { [folder] = 9.5 }).Matched);
        Assert.False(Evaluate(Rule(), conditions, Unit(film), [], free: new Dictionary<Guid, double?> { [folder] = 10 }).Matched);
        var missing = Evaluate(Rule(), conditions, Unit(film), [], free: new Dictionary<Guid, double?> { [folder] = null });
        Assert.True(missing.Unknown);
        Assert.Equal([CleanupErrors.MountMissing], missing.Reasons);
    }

    [Fact]
    public void Empty_tree_matches_nothing()
    {
        Assert.False(Evaluate(Rule(), CleanupConditions.Empty, Unit(Movie()), []).Matched);
        Assert.False(Evaluate(Rule(), And(Or()), Unit(Movie()), []).Matched);
    }

    [Fact]
    public void Tag_exclusion_and_genre_compare_case_insensitive_including_the_series()
    {
        var show = new CleanupItemSnapshot(Guid.CreateVersion7(), Lib, TestKinds.Show, "Serie", Now.AddDays(-400), Tags: CleanupNames.Keys("Archiv"));
        var episode = Episode("E1");
        var unit = new CleanupUnit(episode, [episode], [show]);
        var conditions = And(Leaf(CleanupConditionFields.AddedDaysAgo, CleanupConditionOps.Greater, 30),
            Leaf(CleanupConditionFields.Tag, CleanupConditionOps.NotIn, new[] { "ARCHIV " }));
        Assert.False(Evaluate(Rule(CleanupScope.Episode), conditions, unit, []).Matched);
        var plain = new CleanupUnit(episode, [episode], [show with { Tags = null }]);
        Assert.Equal([CleanupConditionFields.AddedDaysAgo, CleanupConditionFields.Tag], Evaluate(Rule(CleanupScope.Episode), conditions, plain, []).Reasons);
    }

    [Fact]
    public void Version_scope_compares_resolution_size_and_newer_version()
    {
        var uhd = new CleanupVersionSnapshot(Guid.CreateVersion7(), Guid.Empty, 60_000_000_000, 3840, 2160, 40_000_000, []);
        var hd = new CleanupVersionSnapshot(Guid.CreateVersion7(), Guid.Empty, 8_000_000_000, 1920, 800, 8_000_000, []);
        var film = Movie() with { Versions = [uhd, hd] };
        var rule = Rule(CleanupScope.MediaVersion);
        var newer = And(Leaf(CleanupConditionFields.HasNewerVersion, CleanupConditionOps.Equal, true));
        Assert.True(Evaluate(rule, newer, new CleanupUnit(film, [film], null, hd), []).Matched);
        Assert.False(Evaluate(rule, newer, new CleanupUnit(film, [film], null, uhd), []).Matched);

        var bigUhd = And(Leaf(CleanupConditionFields.Resolution, CleanupConditionOps.Equal, "2160p"),
            Leaf(CleanupConditionFields.SizeGb, CleanupConditionOps.Greater, 40));
        var hit = Evaluate(rule, bigUhd, new CleanupUnit(film, [film], null, uhd), []);
        Assert.True(hit.Matched);
        Assert.Equal([CleanupConditionFields.Resolution, CleanupConditionFields.SizeGb], hit.Reasons);
        // Beschnittenes 1080p (800 Zeilen, 1920 Spalten) ist 1080p, nicht 720p.
        Assert.True(Evaluate(rule, And(Leaf(CleanupConditionFields.Resolution, CleanupConditionOps.Equal, "1080p")), new CleanupUnit(film, [film], null, hd), []).Matched);
    }

    [Theory]
    [InlineData(">", 30, 31, true)]
    [InlineData(">", 30, 30, false)]
    [InlineData("<", 30, 29, true)]
    [InlineData("<", 30, 30, false)]
    public void Last_played_days_ago_compares_strictly(string op, int limit, int daysAgo, bool expected)
    {
        var film = Movie();
        var anna = User("anna");
        var states = States((film, anna, new CleanupUserState(LastPlayedAt: Now.AddDays(-daysAgo))));
        Assert.Equal(expected, Evaluate(Rule(), And(Leaf(CleanupConditionFields.LastPlayedDaysAgo, op, limit)), Unit(film), [anna], states).Matched);
    }

    [Fact]
    public void Last_played_never_requires_no_play_by_the_count_set()
    {
        var film = Movie();
        var anna = User("anna");
        var conditions = And(Never(CleanupConditionFields.LastPlayedDaysAgo));
        Assert.True(Evaluate(Rule(), conditions, Unit(film), [anna]).Matched);
        Assert.False(Evaluate(Rule(), conditions, Unit(film), [anna], States((film, anna, new CleanupUserState(LastPlayedAt: Now.AddDays(-500))))).Matched);
        Assert.False(Evaluate(Rule(), conditions, Unit(film), []).Matched);
    }
}
