namespace Snugshelf.ArchitectureTests;

/// <summary>
/// ARCHITECTURE §10/§11: what a user sees of items goes through <c>VisibleItemsFor</c> (<c>Data/Items/VisibleItems</c>).
/// Only the classes of this list read <c>db.Items</c> directly (the same list is in DATA_MODEL "Age rating"). A new class
/// joins only when it must see everything by its purpose (job, hard deletion, scan, refresh, admin view), never one that
/// answers a user, or an item reached through a channel the user may see (M6 wave 0d): <c>ChannelAccess.CanSee</c>
/// covers the clips through the channel rating, and only the program's own item is reachable.
/// </summary>
public class ItemVisibilityTests
{
    /// <summary>Erlaubte Direktleser, Grund je Zeile.</summary>
    public static readonly IReadOnlyDictionary<string, string> AllowedDirectReaders = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Snugshelf.Data.DatabaseMigrator"] = "Nachtrag von SortKey/SearchText nach der Migration (M2 Welle 0a), kein User",
        ["Snugshelf.Data.Items.VisibleItems"] = "der Filter selbst",
        ["Snugshelf.Data.SnugshelfDbContext"] = "Modell",
        ["Snugshelf.Data.Items.ItemPurger"] = "harte Löschung (D53), Job",
        ["Snugshelf.Data.Import.ImportRows"] = "Locks der Quellen vor einer harten Löschung, auch an entfernten Items (D53, M3.5 Welle 0), Job",
        // M3.5 Welle 0b (Review H-8): Namen für die Pläne der Welle 1 vorab festgelegt, damit kein Plan diese Datei ändert.
        ["Snugshelf.Import.Matching.ImportMatcher"] = "Matching-Kern für Lauf, Neuabgleich und IHistorySync (m35-merge), Job",
        ["Snugshelf.Import.Runs.ImportRunJob"] = "Lauf import-run: AddedAt übernehmen, Zustände zusammenführen (m35-merge), Job",
        ["Snugshelf.Import.Sync.HistorySync"] = "inkrementeller Abgleich vor dem Löschen (m35-merge, D21), Job",
        ["Snugshelf.Import.Rematch.ImportRematchJob"] = "Neuabgleich import-rematch: Kandidaten, Nachkommen, Prüfung der Zuordnung (m35-rematch, D40, D49), Job",
        ["Snugshelf.Import.Rematch.ImportMatchService"] = "Vorschläge Titel + Jahr für die manuelle Zuordnung, nur Admins (m35-rematch, D49)",
        ["Snugshelf.Data.Cleanup.ItemHierarchy"] = "nur ParentId für die Ebenen der Lösch-Regeln, auch entfernte Items (D106 (4), M4 Welle 0b), Lauf/Admin",
        // M4 Welle 0b der Welle 1 (Review H-1, wie M3.5 0b H-8): Namen für die Pläne m4-* vorab festgelegt, damit kein Plan diese
        // Datei ändert. Wer ohne Direktlesen auskommt (Titel über VisibleItemsFor(ItemViewer.Admin(…)), Ebenen über ItemHierarchy),
        // braucht keine Zeile; nicht benutzte Zeilen streicht der Nachzug.
        ["Snugshelf.Cleanup.Rules.CleanupMatcher"] = "Auswertung der Regeln für Lauf, Vorschau und erneute Prüfung, Sicht je User über ItemViewer (m4-rules), Lauf/Admin",
        ["Snugshelf.Cleanup.Runs.CleanupRunner"] = "Lauf cleanup-run: Titel und Bibliothek fälliger Kandidaten, auch für niemanden sichtbare (m4-candidates), Job",
        ["Snugshelf.Cleanup.Actions.Files.CleanupFileSet"] = "Nachkommen und Titel für TrashEntry beim Verschieben und Löschen (m4-actions), Job",
        ["Snugshelf.Cleanup.Actions.DeleteViaArr.DeleteViaArrAction"] = "externe IDs des Kandidaten-Items und der Serie für den Abgleich mit *arr (m4-arr-delete), Job",
        ["Snugshelf.Cleanup.Api.CleanupQueries"] = "Titel für Kandidaten und Markierungen in der Admin-Sicht, auch entfernter Items (Kandidaten im Zustand deleted), nur Admins",
        ["Snugshelf.Data.Cleanup.KeepExportPart"] = "Export keeps: nur die Art der eigenen Markierungen, ohne Titel, auch unsichtbare (D96, D101, M4 Welle 0a)",
        ["Snugshelf.Import.Export.UserExporter"] = "Auskunft Art. 15, nur Items der eigenen Events und States, auch unsichtbare (m35-sources, D96)",
        ["Snugshelf.Data.Playback.PlaybackPurgeParticipant"] = "Prüfung der Route DELETE /libraries/{id} auf offene Sessions (D80), Admin",
        ["Snugshelf.Streaming.Playback.DecideFlow"] = "nur Staffel → Serie einer schon über VisibleItemsFor gelesenen Episode (D81, Spurwahl je Serie)",
        // M6 wave 0 (D136, like M3.5 0b and M4 0b): names for m6-wave0 and the wave 1 plans fixed in advance, so no plan
        // changes this file; unused rows are struck by the M6 follow-up.
        ["Snugshelf.Data.LiveTv.LiveTvRows"] = "affected channels and library of purged or merged items, also removed ones (m6-wave0), purge/merge/job",
        ["Snugshelf.Streaming.LiveTv.Schedule.ChannelScheduleBuilder"] = "materializes programs from every item of a source, independent of any viewer (m6-schedule), Job",
        ["Snugshelf.Streaming.LiveTv.Schedule.ChannelRatingCalculator"] = "channel rating over every reachable item and clip, also ones no viewer sees (m6-schedule), Job",
        // M6 wave 0d: the direct readers of the wave 2 plans, fixed in advance like wave 0; wave 2 adds no other.
        ["Snugshelf.Streaming.LiveTv.Runs.ChannelRunSources"] = "files of a channel's programs for the shared channel run, independent of any viewer (m6-livehls), run",
        ["Snugshelf.Streaming.LiveTv.Stitch.ChannelProgramItems"] = "the item of a program the user reached through a channel the user may see, filler clips included, for decide with channelId; ChannelAccess.CanSee covers the clips through the channel rating and only the program's own item is reachable (m6-stitch), user",
        ["Snugshelf.Scanning.Clips.ClipTagService"] = "clip tags from folders and manual tags of clip items (m6-clips), scan/admin and channel creators",
        ["Snugshelf.Scanning.Chapters.ChapterBackfillJob"] = "chapters of every file without a probe marker (m6-chapters), Job",
        ["Snugshelf.Scanning.LibraryScanner"] = "Scan, Job",
        ["Snugshelf.Metadata.Refresh.MetadataRefresher"] = "Refresh und Match, Job",
        ["Snugshelf.Metadata.Refresh.MetadataRefreshJobHandler"] = "Refresh, Job",
        ["Snugshelf.Metadata.Items.ItemService"] = "Admin-Sicht von /items (M1 nur Admins). Die User-Sicht ab M2 nimmt VisibleItemsFor",
        ["Snugshelf.Metadata.Housekeeping.ThemeCacheStep"] = "housekeeping: heruntergeladene Titelmusik ohne Item, auch entfernte Items zählen (D125, D126), Job",
        ["Snugshelf.Server.Libraries.LibraryService"] = "Admin: Bibliotheken verwalten (Zähler beim Entfernen)",
    };

    public static TheoryData<string> Projects()
    {
        var data = new TheoryData<string>();
        foreach (var project in Layering.AllProjects)
        {
            data.Add(project);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void Items_are_read_directly_only_by_allowed_types(string project)
    {
        var hits = ItemQueryScanner.Scan(ArchitectureRules.AssemblyPath(project));

        var forbidden = hits.Except(AllowedDirectReaders.Keys, StringComparer.Ordinal).ToList();

        Assert.Empty(forbidden);
    }
}
