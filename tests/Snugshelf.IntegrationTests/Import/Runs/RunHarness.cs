using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Paths;
using Snugshelf.Import;
using Snugshelf.Import.Runs;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import.Runs;

/// <summary>
/// Hilfen für Lauf-Tests (Plan <c>m35-merge</c>) als Erweiterungen von <see cref="ImportHarness"/> (R-N5: das Gerüst bleibt
/// unverändert). Alle Läufe gegen die Fake-Quelle, nie gegen <c>plex</c>.
/// </summary>
internal static class RunHarness
{
    public static readonly DateTimeOffset T0 = ImportHarness.T0;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Start mit kurzem Scan-Takt, damit ein wartender Lauf schnell prüft.</summary>
    public static Task<ImportHarness> StartAsync(DatabaseKind kind, Postgres.PostgresFixture postgres) =>
        ImportHarness.StartAsync(kind, postgres, s => s.AddSingleton(new ImportRunOptions { ScanPollInterval = TimeSpan.FromMilliseconds(50), BatchSize = 2 }));

    /// <summary>Jeder Ordner jeder Bibliothek gilt als ganz gescannt (Bedingung des Laufs, IMPORT „Ablauf“ 3).</summary>
    public static async Task MarkScannedAsync(this ImportHarness h)
    {
        await using var db = await h.Host.ContextAsync();
        await db.LibraryFolders.ExecuteUpdateAsync(u => u.SetProperty(f => f.InitialScanCompletedAt, T0), Ct);
    }

    public static async Task<Item> AddMovieAsync(this ImportHarness h, string title, string? tmdb, string? file = null, Guid? libraryId = null)
    {
        var item = await h.Host.AddItemAsync(libraryId ?? h.LibraryId, VideoKinds.Movie, title, file: file is null ? null : Path.Combine(h.Folder, file));
        if (tmdb is not null)
            await h.AddExternalIdAsync(item.Id, "tmdb", tmdb);
        // Wie ein Scan ohne belastbare Quelle (der Standard des Enums wäre Import).
        await using var db = await h.Host.ContextAsync();
        await db.Items.Where(i => i.Id == item.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAtSource, AddedAtSource.Scan), Ct);
        return item;
    }

    public static async Task AddExternalIdAsync(this ImportHarness h, Guid itemId, string provider, string value)
    {
        await using var db = await h.Host.ContextAsync();
        db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = provider, Value = value });
        await db.SaveChangesAsync(Ct);
    }

    public static SourceItem Movie(string key, string? tmdb, string? path = null, DateTimeOffset? addedAt = null, bool reliable = true, string library = "1") =>
        new(key, library, ImportItemKind.Movie, tmdb is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["tmdb"] = tmdb },
            null, path, "Film " + key, 1999, addedAt, reliable);

    /// <summary>Account der Fake-Quelle mit eigenem User und Zuordnung.</summary>
    public static async Task<Guid> AddAccountAsync(this ImportHarness h, string key, SourceAccountAccess access = SourceAccountAccess.Full, Guid? sourceId = null)
    {
        var user = await h.Host.AddUserAsync();
        h.Fake.Accounts.Add(new SourceAccount(key, key, null, access));
        await h.MapAccountAsync(sourceId ?? h.SourceId, key, user);
        return user;
    }

    /// <summary>Zustand mit <paramref name="plays"/> Wiedergaben (Historie-ID = Nummer, D90).</summary>
    public static ImportedState State(string sourceItemKey, int playCount, int[] plays, bool watched = false, DateTimeOffset? watchedAt = null, int? rating = null) =>
        new(sourceItemKey, watched, watchedAt, playCount, plays.Length == 0 ? null : T0.AddDays(plays.Max()), 0, rating,
            [.. plays.Select(Play)]);

    public static SourcePlay Play(int n) => new($"{n}:{T0.AddDays(n).ToUnixTimeSeconds()}", T0.AddDays(n));

    public static void SetStates(this ImportHarness h, string account, params ImportedState[] states) => h.Fake.States[account] = [.. states];

    /// <summary>Startet einen Lauf über die API und wartet auf das Ende des Jobs.</summary>
    public static async Task<(Job Job, ImportRunView? Run)> RunAsync(this ImportHarness h, bool dryRun = false, Guid? sourceId = null, JobState expected = JobState.Succeeded)
    {
        var id = sourceId ?? h.SourceId;
        var accepted = await h.Host.ReadAsync<JobAcceptedView>(
            await h.Host.SendAsync(HttpMethod.Post, "/import/runs", new { importSourceId = id, dryRun }), HttpStatusCode.Accepted);
        var job = await h.Host.WaitForJobAsync(accepted.JobId, expected);
        return (job, await h.RunOfJobAsync(job.Id));
    }

    public static async Task<ImportRunView?> RunOfJobAsync(this ImportHarness h, Guid jobId)
    {
        Guid? runId;
        await using (var db = await h.Host.ContextAsync())
            runId = await db.ImportRuns.Where(r => r.JobId == jobId).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(Ct);
        return runId is { } r ? await h.GetRunAsync(r) : null;
    }

    public static async Task<ImportRunView> GetRunAsync(this ImportHarness h, Guid runId) =>
        await h.Host.ReadAsync<ImportRunView>(await h.Host.SendAsync(HttpMethod.Get, $"/import/runs/{runId}"));

    public static async Task SetPathMappingsAsync(this ImportHarness h, params PathMapping[] mappings)
    {
        await using var db = await h.Host.ContextAsync();
        var json = JsonSerializer.Serialize(mappings, JobJson.Options);
        await db.ImportSources.Where(s => s.Id == h.SourceId).ExecuteUpdateAsync(u => u.SetProperty(s => s.PathMappings, json), Ct);
    }

    public static async Task<UserItemState?> StateAsync(this ImportHarness h, Guid userId, Guid itemId)
    {
        await using var db = await h.Host.ContextAsync();
        return await db.UserItemStates.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId && s.ItemId == itemId, Ct);
    }

    public static async Task<List<PlayEvent>> EventsAsync(this ImportHarness h, Guid userId)
    {
        await using var db = await h.Host.ContextAsync();
        return await db.PlayEvents.AsNoTracking().Where(e => e.UserId == userId).ToListAsync(Ct);
    }

    internal sealed record JobAcceptedView(Guid JobId);
}
