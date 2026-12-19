using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Events;

/// <summary>
/// Client-Event <c>cleanup-candidate</c> (M4 Welle 0b, Review M-9): Zustand eines Kandidaten an einem Item, für Badge und
/// Banner. Wer das Item sieht (<c>EventVisibility.CanSeeItem</c>). Ohne User und Notiz einer Behalten-Markierung;
/// <see cref="DeleteAt"/> nur bei aktiven Kandidaten. Übersetzt <c>Server/Events/CleanupEventPublisher</c> aus
/// <see cref="CleanupCandidateChanged"/>.
/// </summary>
public sealed record CleanupCandidateClientEvent(
    Guid LibraryId, Guid ItemId, int? EffectiveAgeRating, CleanupCandidateState State, DateTimeOffset? DeleteAt) : IItemClientEvent
{
    public string EventType => ClientEventTypes.CleanupCandidate;

    public object Data => new { itemId = ItemId, libraryId = LibraryId, state = State, deleteAt = DeleteAt };
}

/// <summary>Client-Event <c>cleanup-run</c>: Lauf begonnen, angehalten oder beendet, mit Zählern. Nur Admins.</summary>
public sealed record CleanupRunClientEvent(
    Guid RunId, Guid? RuleId, CleanupRunState State, CleanupPausedReason? PausedReason, int Items, long Bytes) : IClientEvent
{
    public string EventType => ClientEventTypes.CleanupRun;

    public object Data => new { runId = RunId, ruleId = RuleId, state = State, pausedReason = PausedReason, items = Items, bytes = Bytes };
}
