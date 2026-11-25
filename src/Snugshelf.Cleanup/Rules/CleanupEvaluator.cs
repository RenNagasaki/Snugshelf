using System.Text.Json;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// Reine Auswertung einer Einheit (DELETION_RULES §Bedingungen, „Alle User“, „Je Item“, §Ausnahmen; D19, D27, D30), ohne DB.
/// Dreiwertig: eine Bedingung, die sich nicht entscheiden lässt (*arr nicht erreichbar, Platz nicht messbar), ist
/// <em>unbekannt</em>, und unbekannt trifft nie. Ein leerer Baum (auch eine leere Gruppe) trifft nichts.
/// <para>
/// Zählmenge je Einheit: User der Regel-Zählmenge, die in der Bibliothek zählen und das Item selbst sehen
/// (<see cref="CleanupCountedUser.CountsFor"/>). Bei Staffel/Serie zählen je User nur die sichtbaren Episoden, sieht er
/// keine, fällt er heraus. Bleibt niemand, ist jede Historien-Bedingung falsch (leere Menge, auch <c>noUser</c>).
/// </para>
/// </summary>
public static class CleanupEvaluator
{
    private enum Tri { False, True, Unknown }

    private sealed record Outcome(Tri Value, IReadOnlyList<string> Reasons, string? UnknownCode)
    {
        public static Outcome False { get; } = new(Tri.False, [], null);
    }

    public static CleanupVerdict Evaluate(CleanupEvaluationContext context, CleanupUnit unit, CleanupUnitFacts facts)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(facts);
        var history = new History(context, unit, facts);
        var outcome = Node(context.Conditions, context, unit, facts, history);
        var met = outcome.Value == Tri.True;
        string? held = null;
        if (met)
        {
            if (facts.Keep is not null)
                held = CleanupHoldReasons.Keep;
            else if (facts.ActivePlayback)
                held = CleanupHoldReasons.ActivePlayback;
            else if (context.Rule.ExcludeContinuing && unit.Parents.Prepend(unit.Item).Any(i => i.SeriesStatus == SeriesStatus.Continuing))
                held = CleanupHoldReasons.Continuing;
        }
        var reasons = outcome.Value switch
        {
            Tri.True => outcome.Reasons.Distinct(StringComparer.Ordinal).ToList(),
            Tri.Unknown when outcome.UnknownCode is { } code => [code],
            _ => [],
        };
        return new CleanupVerdict(met && held is null, met, outcome.Value == Tri.Unknown, reasons, history.WaitingFor, held, facts.Keep);
    }

    private static Outcome Node(CleanupConditionNode node, CleanupEvaluationContext context, CleanupUnit unit, CleanupUnitFacts facts, History history)
    {
        if (node.Group is { } group)
        {
            var children = node.Children ?? [];
            if (children.Count == 0)
                return Outcome.False;
            var results = children.Select(c => Node(c, context, unit, facts, history)).ToList();
            if (group == CleanupConditionOps.Or)
            {
                var trueOnes = results.Where(r => r.Value == Tri.True).ToList();
                if (trueOnes.Count > 0)
                    return new Outcome(Tri.True, [.. trueOnes.SelectMany(r => r.Reasons)], null);
                return results.FirstOrDefault(r => r.Value == Tri.Unknown) ?? Outcome.False;
            }
            if (results.Any(r => r.Value == Tri.False))
                return Outcome.False;
            return results.FirstOrDefault(r => r.Value == Tri.Unknown) ?? new Outcome(Tri.True, [.. results.SelectMany(r => r.Reasons)], null);
        }
        var value = Leaf(node, context, unit, facts, history, out var unknownCode);
        return value switch
        {
            Tri.True => new Outcome(Tri.True, [node.Field!], null),
            Tri.Unknown => new Outcome(Tri.Unknown, [], unknownCode),
            _ => Outcome.False,
        };
    }

    private static Tri Leaf(CleanupConditionNode node, CleanupEvaluationContext context, CleanupUnit unit, CleanupUnitFacts facts, History history,
        out string? unknownCode)
    {
        unknownCode = null;
        var op = node.Op!;
        var value = node.Value;
        var now = context.Now;
        switch (node.Field)
        {
            case CleanupConditionFields.AddedDaysAgo:
            {
                var added = unit.Item.ReactivatedAt is { } reactivated && reactivated > unit.Item.AddedAt ? reactivated : unit.Item.AddedAt;
                return Compare(Days(now, added), op, Number(value));
            }
            case CleanupConditionFields.LastPlayedDaysAgo:
            {
                if (history.Users.Count == 0)
                    return Tri.False;
                var last = history.LastPlayed;
                if (op == CleanupConditionOps.Never)
                    return Bool(last is null);
                return last is { } at ? Compare(Days(now, at), op, Number(value)) : Tri.False;
            }
            case CleanupConditionFields.WatchedBy:
                return Bool(history.WatchedBy(value!.Value.GetString()!));
            case CleanupConditionFields.WatchedDaysAgo:
                return history.WatchedAt(context.Conditions) is { } watched ? Compare(Days(now, watched), op, Number(value)) : Tri.False;
            case CleanupConditionFields.PlayCount:
                return history.Users.Count == 0 ? Tri.False : Compare(history.Plays, op, Number(value));
            case CleanupConditionFields.Rating:
                return unit.Item.Rating is { } rating ? Compare(rating, op, Number(value)) : Tri.False;
            case CleanupConditionFields.UserRating:
                return history.UserRating is { } userRating ? Compare(userRating, op, Number(value)) : Tri.False;
            case CleanupConditionFields.ReleaseYear:
            {
                var year = unit.Item.Year ?? unit.Parents.Select(p => p.Year).FirstOrDefault(y => y is not null);
                return year is { } y2 ? Compare(y2, op, Number(value)) : Tri.False;
            }
            case CleanupConditionFields.SizeGb:
                return unit.Versions.Count == 0 ? Tri.False : Compare(unit.Bytes / (double)CleanupResolutions.BytesPerGb, op, Number(value));
            case CleanupConditionFields.Resolution:
            {
                if (unit.Versions.Count == 0)
                    return Tri.False;
                var rank = unit.Versions.Max(CleanupResolutions.Rank);
                var wanted = CleanupResolutions.Rank(value!.Value.GetString()!);
                return Bool(op == CleanupConditionOps.Equal ? rank == wanted : rank > wanted);
            }
            case CleanupConditionFields.HasNewerVersion:
                return unit.Version is { } version
                    ? Bool(CleanupResolutions.HasBetter(version, unit.Item.ActiveVersions) == value!.Value.GetBoolean())
                    : Tri.False;
            case CleanupConditionFields.DiskFreePercent:
            {
                var folders = unit.Versions.SelectMany(v => v.FolderIds).Distinct().ToList();
                var free = folders.Select(f => context.FolderFreePercent?.GetValueOrDefault(f)).ToList();
                if (folders.Count == 0 || free.Any(f => f is null))
                {
                    unknownCode = CleanupErrors.MountMissing;
                    return Tri.Unknown;
                }
                return Bool(free.Any(f => f!.Value < Number(value)));
            }
            case CleanupConditionFields.Genre:
                return Names(op, value, unit.Parents.Prepend(unit.Item).SelectMany(i => i.GenreKeys));
            case CleanupConditionFields.Tag:
                return Names(op, value, unit.Parents.Prepend(unit.Item).SelectMany(i => i.TagKeys));
            case CleanupConditionFields.Collection:
                return Names(op, value, unit.Parents.Prepend(unit.Item).SelectMany(i => i.CollectionKeys));
            case CleanupConditionFields.InArrMonitored:
                if (!facts.ArrMonitored.Known)
                {
                    unknownCode = CleanupErrors.ArrUnavailable;
                    return Tri.Unknown;
                }
                return Bool(facts.ArrMonitored.Monitored == value!.Value.GetBoolean());
            default:
                return Tri.False;
        }
    }

    private static Tri Names(string op, JsonElement? value, IEnumerable<string> keys)
    {
        var have = keys.ToHashSet(StringComparer.Ordinal);
        var hit = value!.Value.EnumerateArray().Any(e => have.Contains(CleanupNames.Key(e.GetString()!)));
        return Bool(op == CleanupConditionOps.In ? hit : !hit);
    }

    private static double Days(DateTimeOffset now, DateTimeOffset at) => (now - at).TotalDays;

    private static double Number(JsonElement? value) => value!.Value.GetDouble();

    private static Tri Compare(double actual, string op, double wanted) => Bool(op switch
    {
        CleanupConditionOps.Greater => actual > wanted,
        CleanupConditionOps.Less => actual < wanted,
        CleanupConditionOps.Equal => actual == wanted,
        _ => false,
    });

    private static Tri Bool(bool value) => value ? Tri.True : Tri.False;

    /// <summary>Historie einer Einheit über die Zählmenge, einmal je Einheit berechnet.</summary>
    private sealed class History
    {
        private readonly List<(Guid UserId, bool Watched, DateTimeOffset? WatchedAt)> _users = [];

        public History(CleanupEvaluationContext context, CleanupUnit unit, CleanupUnitFacts facts)
        {
            var ratings = new List<int>();
            var plays = 0;
            DateTimeOffset? lastPlayed = null;
            foreach (var user in context.Users.Where(u => u.CountsFor(unit.Item)))
            {
                var leaves = unit.Leaves.Where(l => user.Viewer.CanSee(l.LibraryId, l.EffectiveAgeRating)).ToList();
                if (leaves.Count == 0)
                    continue;
                var watched = true;
                DateTimeOffset? watchedAt = null;
                foreach (var leaf in leaves)
                {
                    var state = facts.States.GetValueOrDefault((leaf.Id, user.UserId));
                    var reactivated = leaf.ReactivatedAt;
                    var leafWatched = state is { Watched: true } && (reactivated is null || state.WatchedChangedAt > reactivated);
                    watched &= leafWatched;
                    if (leafWatched && state!.WatchedChangedAt is { } at && (watchedAt is null || at > watchedAt))
                        watchedAt = at;
                    if (state?.LastPlayedAt is { } played && (reactivated is null || played > reactivated) && (lastPlayed is null || played > lastPlayed))
                        lastPlayed = played;
                    plays += state is null ? 0 : reactivated is null ? state.PlayCount : state.PlaysAfterReactivation ?? 0;
                }
                if (facts.States.GetValueOrDefault((unit.Item.Id, user.UserId))?.Rating is { } rating)
                    ratings.Add(rating);
                _users.Add((user.UserId, watched, watched ? watchedAt : null));
            }
            Plays = plays;
            LastPlayed = lastPlayed;
            UserRating = ratings.Count == 0 ? null : ratings.Average();
            WaitingFor = [.. _users.Where(u => !u.Watched).Select(u => u.UserId)];
        }

        public IReadOnlyList<Guid> Users => [.. _users.Select(u => u.UserId)];

        public IReadOnlyList<Guid> WaitingFor { get; }

        public int Plays { get; }

        public DateTimeOffset? LastPlayed { get; }

        public double? UserRating { get; }

        public bool WatchedBy(string mode) => _users.Count > 0 && mode switch
        {
            "allUsers" => _users.All(u => u.Watched),
            "anyUser" => _users.Any(u => u.Watched),
            "noUser" => _users.All(u => !u.Watched),
            _ => false,
        };

        /// <summary>
        /// Spätester Gesehen-Zeitpunkt der User, die die <c>watchedBy</c>-Bedingung des Baums erfüllen (ohne sie: aller
        /// User, die gesehen haben). Bei <c>allUsers</c> nur, wenn alle gesehen haben; <c>noUser</c> hat keinen.
        /// </summary>
        public DateTimeOffset? WatchedAt(CleanupConditionNode conditions)
        {
            var mode = FirstWatchedBy(conditions);
            if (mode == "allUsers" && !WatchedBy(mode))
                return null;
            if (mode == "noUser")
                return null;
            return _users.Where(u => u.Watched).Select(u => u.WatchedAt).Max();
        }

        private static string? FirstWatchedBy(CleanupConditionNode node)
        {
            if (node.Field == CleanupConditionFields.WatchedBy && node.Value is { ValueKind: JsonValueKind.String } value)
                return value.GetString();
            return (node.Children ?? []).Select(FirstWatchedBy).FirstOrDefault(m => m is not null);
        }
    }
}

/// <summary>
/// Auflösungsklassen der Bedingung <c>resolution</c> (<see cref="CleanupConditionOps.Resolutions"/>) mit ~5 % Spielraum wie
/// <c>Metadata.Items.ItemResolutions</c> (beschnittene Filme), und „bessere Version“ für <c>hasNewerVersion</c>.
/// </summary>
public static class CleanupResolutions
{
    public const long BytesPerGb = 1_000_000_000;

    public static int Rank(string resolution) => resolution switch
    {
        "2160p" => 4,
        "1080p" => 3,
        "720p" => 2,
        "480p" => 1,
        _ => 0,
    };

    public static int Rank(CleanupVersionSnapshot version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var height = version.Height ?? 0;
        var width = version.Width ?? 0;
        if (height >= 2000 || width >= 3600)
            return 4;
        if (height >= 1000 || width >= 1800)
            return 3;
        if (height >= 680 || width >= 1200)
            return 2;
        if (height >= 450 || width >= 600)
            return 1;
        return 0;
    }

    /// <summary>Gibt es unter <paramref name="versions"/> eine andere mit höherer Klasse, bei gleicher Klasse höherer Bitrate?</summary>
    public static bool HasBetter(CleanupVersionSnapshot version, IEnumerable<CleanupVersionSnapshot> versions)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(versions);
        var rank = Rank(version);
        return versions.Any(v => v.Id != version.Id && (Rank(v) > rank || (Rank(v) == rank && (v.Bitrate ?? 0) > (version.Bitrate ?? 0))));
    }
}
