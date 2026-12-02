namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Sequencer;

/// <summary>
/// What <c>Count</c> counts and what <c>Shuffle</c> and <c>Random</c> choose (decision Q2): one item, or the consecutive
/// parts of a multi-part episode, placed whole.
/// </summary>
internal sealed record ContentUnit(IReadOnlyList<SourceItem> Items)
{
    public Guid Key => Items[0].ItemId;
}

/// <summary>A unit chosen for an entry and the entry position after it; <see cref="NewRound"/> when the pick opened a round.</summary>
internal sealed record SequencerPick(ContentUnit Unit, EntryPosition After, bool NewRound);
