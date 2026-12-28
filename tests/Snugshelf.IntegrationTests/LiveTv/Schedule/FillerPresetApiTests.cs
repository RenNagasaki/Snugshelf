using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// Filler presets (plan <c>m6-schedule</c> T5, acceptance "Filler presets"): CRUD with version, tag normal form, rules per
/// role, the clip library check, role change while used, the creation right, and the stale flag, schedule version and
/// rebuild requests of the channels using a preset, and the lock set of a write: a channel that starts using the preset
/// while the write takes the locks is locked and marked too, a set that keeps growing answers 409 without changes.
/// Both providers.
/// </summary>
public sealed class FillerPresetApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Input(string name = "Ads", string role = "preRoll", string condition = "always", int clipCount = 2, string order = "shuffle",
        string? midRollMode = null, int? intervalMinutes = null, int? minSpacingMinutes = null, Guid? clipLibraryId = null, string? clipTag = "ads",
        long? version = null) => new
        {
            name,
            role,
            condition,
            clipCount,
            order,
            midRollMode,
            intervalMinutes,
            minSpacingMinutes,
            clipLibraryId,
            clipTag,
            version,
        };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Crud_normalizes_the_tag_checks_the_version_and_hides_other_owners_presets(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var owner = await rig.UserAsync(canCreate: true);
        var stranger = await rig.UserAsync(canCreate: true);

        var created = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Post, "/filler-presets", Input(clipTag: "  Ads   Night "), owner),
            HttpStatusCode.Created);
        var tooLong = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Post, "/filler-presets", Input(clipTag: new string('a', 101)), owner));
        var replaced = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{created.Id}",
            Input(name: "Night ads", clipCount: 3, version: created.Version), owner));
        var stale = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{created.Id}", Input(version: created.Version), owner));
        var noVersion = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{created.Id}", Input(), owner));
        var foreignGet = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/filler-presets/{created.Id}", userId: stranger));
        var foreignPut = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{created.Id}",
            Input(version: replaced.Version), stranger));
        var foreignDelete = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Delete, $"/filler-presets/{created.Id}", userId: stranger));
        var strangerList = await rig.ReadAsync<List<FillerPresetView>>(await rig.SendAsync(HttpMethod.Get, "/filler-presets", userId: stranger));
        var adminGet = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Get, $"/filler-presets/{created.Id}"));
        var ownerList = await rig.ReadAsync<List<FillerPresetView>>(await rig.SendAsync(HttpMethod.Get, "/filler-presets", userId: owner));
        var deleted = await rig.SendAsync(HttpMethod.Delete, $"/filler-presets/{created.Id}", userId: owner);
        var gone = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/filler-presets/{created.Id}", userId: owner));

        Assert.Equal("ads night", created.ClipTag);
        Assert.Equal(8, created.MinSpacingMinutes);
        Assert.Equal(owner, created.OwnerUserId);
        Assert.True(created.CanEdit);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "clipTag"), tooLong);
        Assert.Equal("Night ads", replaced.Name);
        Assert.Equal(3, replaced.ClipCount);
        Assert.Equal("ads", replaced.ClipTag);
        Assert.Equal(created.Version + 1, replaced.Version);
        Assert.Equal((HttpStatusCode.Conflict, LiveTvErrors.FillerPresetVersionConflict, (string?)null), stale);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "version"), noVersion);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.FillerPresetNotFound, (string?)null), foreignGet);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.FillerPresetNotFound, (string?)null), foreignPut);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.FillerPresetNotFound, (string?)null), foreignDelete);
        Assert.Empty(strangerList);
        Assert.True(adminGet.CanEdit);
        Assert.Equal([created.Id], ownerList.Select(p => p.Id));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.FillerPresetNotFound, (string?)null), gone);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rules_per_role_and_the_clip_library_are_checked(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var seed = new ScheduleSeed();
        var clips = seed.Library(VideoTypeNames.Clips);
        var hiddenClips = seed.Library(VideoTypeNames.Clips);
        var movies = seed.Library(VideoTypeNames.Movies);
        await rig.SaveAsync(seed);
        var owner = await rig.UserAsync(canCreate: true, libraries: [clips.Id, movies.Id]);

        async Task<string?> FieldAsync(object input)
        {
            var (status, code, field) = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Post, "/filler-presets", input, owner));
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("request.invalid", code);
            return field;
        }

        Assert.Equal("midRollMode", await FieldAsync(Input(role: "midRoll", intervalMinutes: 10)));
        Assert.Equal("intervalMinutes", await FieldAsync(Input(role: "midRoll", midRollMode: "chapters")));
        Assert.Equal("intervalMinutes", await FieldAsync(Input(role: "midRoll", midRollMode: "interval", intervalMinutes: 4)));
        Assert.Equal("condition", await FieldAsync(Input(role: "midRoll", condition: "kindChange", midRollMode: "chapters", intervalMinutes: 10)));
        Assert.Equal("condition", await FieldAsync(Input(role: "tail", condition: "seriesChange")));
        Assert.Equal("condition", await FieldAsync(Input(role: "fallback", condition: "kindChange")));
        Assert.Equal("midRollMode", await FieldAsync(Input(role: "preRoll", midRollMode: "chapters")));
        Assert.Equal("clipLibraryId", await FieldAsync(Input(clipTag: null)));
        Assert.Equal("clipLibraryId", await FieldAsync(Input(clipTag: "   ")));
        Assert.Equal("clipLibraryId", await FieldAsync(Input(clipLibraryId: movies.Id)));
        Assert.Equal("clipLibraryId", await FieldAsync(Input(clipLibraryId: hiddenClips.Id)));
        Assert.Equal("clipCount", await FieldAsync(Input(clipCount: 11)));

        var midRoll = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Post, "/filler-presets",
            Input(role: "midRoll", midRollMode: "chapters", intervalMinutes: 10, minSpacingMinutes: 5, clipLibraryId: clips.Id, clipTag: null), owner),
            HttpStatusCode.Created);
        var ident = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Post, "/filler-presets",
            Input(role: "ident", condition: "seriesChange"), owner), HttpStatusCode.Created);
        Assert.Equal((MidRollMode.Chapters, 10, 5, clips.Id), (midRoll.MidRollMode!.Value, midRoll.IntervalMinutes!.Value, midRoll.MinSpacingMinutes, midRoll.ClipLibraryId!.Value));
        Assert.Null(midRoll.ClipTag);
        Assert.Equal(FillerCondition.SeriesChange, ident.Condition);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Role_change_is_refused_while_a_channel_uses_the_preset_and_writes_mark_its_channels(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var preset = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Post, "/filler-presets", Input()), HttpStatusCode.Created);
        var unused = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Post, "/filler-presets", Input(name: "Other")), HttpStatusCode.Created);
        var user = await rig.CreateChannelAsync("User");
        var bystander = await rig.CreateChannelAsync("Bystander");
        await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{user.Id}/schedule",
            new { blocks = Array.Empty<object>(), fillers = new[] { new { role = "preRoll", fillerPresetId = preset.Id } }, version = 0 }));
        await using (var lease = await rig.ContextAsync())
            await lease.Db.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, false), Ct);
        rig.ClearRecorded();

        var roleChange = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{preset.Id}",
            Input(role: "postRoll", version: preset.Version)));
        var unusedChange = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{unused.Id}",
            Input(role: "postRoll", version: unused.Version)));
        var requestsAfterUnused = rig.Requests.Requests.ToList();
        var replaced = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{preset.Id}",
            Input(clipCount: 4, version: preset.Version)));
        var afterReplace = await rig.ChannelAsync(user.Id);
        var replaceRequests = rig.Requests.Requests.ToList();
        rig.ClearRecorded();
        await using (var lease = await rig.ContextAsync())
            await lease.Db.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, false), Ct);
        var deleted = await rig.SendAsync(HttpMethod.Delete, $"/filler-presets/{preset.Id}");

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "role"), roleChange);
        Assert.Equal(FillerRole.PostRoll, unusedChange.Role);
        Assert.Empty(requestsAfterUnused);
        Assert.Equal(4, replaced.ClipCount);
        Assert.True(afterReplace.RatingStale);
        Assert.Equal(1, afterReplace.ScheduleVersion);
        Assert.Equal([new ChannelScheduleRequest(user.Id, ChannelScheduleOperation.RebuildFrom, LiveTvApiRig.Now)], replaceRequests);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var afterDelete = await rig.ChannelAsync(user.Id);
        Assert.True(afterDelete.RatingStale);
        Assert.Equal(2, afterDelete.ScheduleVersion);
        var untouched = await rig.ChannelAsync(bystander.Id);
        Assert.False(untouched.RatingStale);
        Assert.Equal(0, untouched.ScheduleVersion);
        Assert.Equal([new ChannelScheduleRequest(user.Id, ChannelScheduleOperation.RebuildFrom, LiveTvApiRig.Now)], rig.Requests.Requests);
        Assert.Equal([ChannelChange.Updated, ChannelChange.Removed], rig.Events.Select(e => e.Change));
        await using var check = await rig.ContextAsync();
        Assert.False(await check.Db.ChannelFillers.AnyAsync(Ct));
    }

    /// <summary>
    /// Attaches the next waiting channel to the preset whenever the anchor channel's lock is taken, like a schedule
    /// <c>PUT</c> of another channel committing between the write's read and its locks (one per lock round).
    /// </summary>
    private sealed class AttachingLocks : IJobLock
    {
        private readonly InProcessJobLock _inner = new();

        public Func<Task<SnugshelfDbContext>>? Contexts { get; set; }

        public Queue<Guid> Waiting { get; } = new();

        public Guid PresetId { get; set; }

        public string? AnchorKey { get; set; }

        public Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken) => _inner.TryAcquireAsync(key, cancellationToken);

        public async Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken)
        {
            if (key == AnchorKey && Contexts is not null && Waiting.TryDequeue(out var channelId))
            {
                await using var db = await Contexts();
                db.ChannelFillers.Add(new ChannelFiller { ChannelId = channelId, Role = FillerRole.PreRoll, FillerPresetId = PresetId });
                await db.SaveChangesAsync(cancellationToken);
            }
            return await _inner.AcquireAsync(key, cancellationToken);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_starting_to_use_the_preset_during_the_locks_is_locked_and_marked_and_an_ever_growing_set_answers_409(DatabaseKind kind)
    {
        var locks = new AttachingLocks();
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres, s => s.AddSingleton<IJobLock>(locks));
        var preset = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Post, "/filler-presets", Input()), HttpStatusCode.Created);
        var user = await rig.CreateChannelAsync("User");
        var late = await rig.CreateChannelAsync("Late");
        await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{user.Id}/schedule",
            new { blocks = Array.Empty<object>(), fillers = new[] { new { role = "preRoll", fillerPresetId = preset.Id } }, version = 0 }));
        var spare = new List<Guid>();
        for (var i = 0; i < 6; i++)
            spare.Add((await rig.CreateChannelAsync($"Spare {i}")).Id);
        await using (var lease = await rig.ContextAsync())
            await lease.Db.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, false), Ct);
        rig.ClearRecorded();
        locks.Contexts = rig.Host.ContextAsync;
        locks.PresetId = preset.Id;
        locks.AnchorKey = JobLockKeys.Channel(user.Id);

        locks.Waiting.Enqueue(late.Id);
        var replaced = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{preset.Id}",
            Input(clipCount: 4, version: preset.Version)));
        var replaceRequests = rig.Requests.Requests.ToList();
        var lateAfterReplace = await rig.ChannelAsync(late.Id);
        await using (var lease = await rig.ContextAsync())
            await lease.Db.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.RatingStale, false), Ct);
        rig.ClearRecorded();

        foreach (var id in spare)
            locks.Waiting.Enqueue(id);
        var busy = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Delete, $"/filler-presets/{preset.Id}"));
        var requestsAfterBusy = rig.Requests.Requests.Count + rig.Events.Count;
        var waitingAfterBusy = locks.Waiting.ToList();
        int usersAfterBusy;
        bool staleAfterBusy;
        await using (var lease = await rig.ContextAsync())
        {
            usersAfterBusy = await lease.Db.ChannelFillers.CountAsync(f => f.FillerPresetId == preset.Id, Ct);
            staleAfterBusy = await lease.Db.Channels.AnyAsync(c => c.RatingStale, Ct);
        }
        var deleted = await rig.SendAsync(HttpMethod.Delete, $"/filler-presets/{preset.Id}");

        Assert.Equal(4, replaced.ClipCount);
        Assert.True(lateAfterReplace.RatingStale);
        Assert.Equal(new[] { user.Id, late.Id }.Order().Select(id => new ChannelScheduleRequest(id, ChannelScheduleOperation.RebuildFrom, LiveTvApiRig.Now)),
            replaceRequests);
        Assert.Equal((HttpStatusCode.Conflict, LiveTvErrors.FillerPresetVersionConflict, (string?)null), busy);
        Assert.Equal(0, requestsAfterBusy);
        Assert.Equal(2 + 5, usersAfterBusy);
        Assert.False(staleAfterBusy);
        Assert.Equal([spare[5]], waitingAfterBusy);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(new[] { user.Id, late.Id }.Concat(spare.Take(6)).Order(), rig.Requests.Requests.Select(r => r.ChannelId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Own_presets_stay_editable_after_the_right_is_revoked_but_creating_is_refused(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var owner = await rig.UserAsync(canCreate: true);
        var preset = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Post, "/filler-presets", Input(), owner), HttpStatusCode.Created);
        await rig.SetCreatorsAsync(LiveTvCreators.Admins);

        var edited = await rig.ReadAsync<FillerPresetView>(await rig.SendAsync(HttpMethod.Put, $"/filler-presets/{preset.Id}",
            Input(name: "Still mine", version: preset.Version), owner));
        var create = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Post, "/filler-presets", Input(), owner));

        Assert.Equal("Still mine", edited.Name);
        Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.CreateForbidden, (string?)null), create);
    }
}
