using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Core.Tests;

/// <summary>Verträge des Imports (M3.5 Welle 0): Zusammenführen wartender <c>import-rematch</c> (Review Restplan M-10), Sekunden-Normalisierung.</summary>
public class ImportContractsTests
{
    [Fact]
    public void Waiting_rematch_jobs_merge_into_one()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var source = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var queued = JobRequest.Create(JobKinds.ImportRematch, null, null,
            new ImportRematchJobParameters(ItemIds: [a], Assignments: [new ManualMatchAssignment(source, null)])).Parameters;
        var incoming = JobRequest.Create(JobKinds.ImportRematch, null, null,
            new ImportRematchJobParameters(ItemIds: [a, b], LibraryIds: [b], Assignments: [new ManualMatchAssignment(source, item)])).Parameters;

        var merged = System.Text.Json.JsonSerializer.Deserialize<ImportRematchJobParameters>(
            JobKinds.MergeWhileQueued[JobKinds.ImportRematch](queued, incoming), JobJson.Options)!;

        Assert.Equal([a, b], merged.ItemIds);
        Assert.Equal([b], merged.LibraryIds);
        Assert.Null(merged.SourceItemIds);
        Assert.Equal(item, Assert.Single(merged.Assignments!).ItemId);
    }

    [Fact]
    public void Source_state_cuts_times_to_whole_seconds()
    {
        var at = new DateTimeOffset(2026, 11, 1, 12, 0, 0, 750, TimeSpan.Zero);
        var state = ImportedSourceState.From(new ImportedState("k", true, at, 2, at, 0, 80, []));

        Assert.Equal(at.AddMilliseconds(-750), state.WatchedAt);
        Assert.Equal(state, ImportedSourceState.FromJson(state.ToJson()));
    }

    [Fact]
    public void Progress_event_data_serializes_without_the_event_itself()
    {
        var evt = new ImportProgressEvent(Guid.CreateVersion7(), null, Guid.CreateVersion7(), "states", 0.5,
            new Dictionary<string, long> { ["imported"] = 3 });

        var json = System.Text.Json.JsonSerializer.Serialize(evt.Data, evt.Data.GetType());

        Assert.Contains("\"phase\":\"states\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("EventType", json, StringComparison.Ordinal);
    }
}
