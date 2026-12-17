using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Kinds.TestLibraryTypes;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// A Live TV channel over test library types (D165): a <c>serie</c> source in episode order with a multi-part
/// <c>folge</c> kept together, pre-rolls from a <c>testschnipsel</c> filler preset. Both providers.
/// </summary>
public sealed class RoleLiveTvTests(PostgresFixture postgres)
{
    /// <summary>Monday 2026-12-07 00:00 UTC.</summary>
    private static readonly DateTimeOffset T = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_serie_channel_plays_the_folgen_in_order_with_the_two_part_folge_together_and_schnipsel_pre_rolls(DatabaseKind kind)
    {
        await using var rig = await ScheduleRig.StartAsync(kind, postgres, T, AddTo);
        var scene = new ScheduleScene();
        var serien = scene.Library(Serien);
        var schnipsel = scene.Library(Schnipsel);
        var serie = scene.Seed.Item(serien, TestLibraryTypes.Serie, "Dark", createdAt: ScheduleScene.Early);
        var staffel = scene.Seed.Item(serien, Staffel, "Staffel 1", serie, 1, createdAt: ScheduleScene.Early);
        string[] titles = ["Anfang", "Doppel (1)", "Doppel (2)", "Ende"];
        var folgen = new List<Item>();
        for (var n = 1; n <= titles.Length; n++)
        {
            var folge = scene.Seed.Item(serien, Folge, titles[n - 1], staffel, n, createdAt: ScheduleScene.Early, seasonNumber: 1);
            scene.Seed.Version(folge, ScheduleScene.Ms(20));
            folgen.Add(folge);
        }
        var spot = scene.Seed.Item(schnipsel, SchnipselKind, "Spot", createdAt: ScheduleScene.Early);
        scene.Seed.Version(spot, 30_000);
        var channel = scene.Channel(rig.AdminId, T);
        var block = scene.Block(channel, ScheduleScene.EveryDay, 0);
        var entry = scene.Entry(block, ScheduleSourceKind.Show, serie.Id, ScheduleOrder.Shuffle, SchedulePlayMode.Flood);
        entry.KeepMultiPartTogether = true;
        scene.Filler(channel, scene.Preset(rig.AdminId, FillerRole.PreRoll, "ads"));
        await rig.SaveAsync(scene);
        await using (var db = await rig.Host.ContextAsync())
        {
            db.ClipTags.Add(new ClipTag { ItemId = spot.Id, Tag = "ads", Source = ClipTagSource.Manual });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        rig.HorizonHours = 6;

        await rig.RunAsync(channel.Id);

        var rows = await rig.RowsAsync(channel.Id);
        Timeline.AssertContiguous(rows, T, T.AddHours(6));
        Assert.All(rows.Where(r => r.Role != ProgramRole.Content), r => Assert.Equal((ProgramRole.PreRoll, spot.Id, "Spot"), (r.Role, r.ItemId, r.Title)));
        var content = rows.Where(r => r.Role == ProgramRole.Content).ToList();
        Assert.Equal(content.Count, rows.Count(r => r.Role == ProgramRole.PreRoll));
        var names = folgen.ToDictionary(f => f.Id, f => $"Dark - S01E{f.IndexNumber:00} - {f.Title}");
        Assert.All(content, r => Assert.Equal(names[r.ItemId!.Value], r.Title));
        Assert.Equal(18, content.Count);
        var played = content.Select(r => folgen.FindIndex(f => f.Id == r.ItemId)).ToList();
        for (var round = 0; round + 4 <= played.Count; round += 4)
            Assert.Equal([0, 1, 2, 3], played.Skip(round).Take(4).Order());
        for (var i = 0; i < played.Count; i++)
        {
            if (played[i] == 1)
                Assert.True(i + 1 == played.Count || played[i + 1] == 2, $"part 2 follows part 1 at {i}: {string.Join(",", played)}");
            if (played[i] == 2)
                Assert.True(i > 0 && played[i - 1] == 1, $"part 2 comes right after part 1 at {i}: {string.Join(",", played)}");
        }
    }
}
