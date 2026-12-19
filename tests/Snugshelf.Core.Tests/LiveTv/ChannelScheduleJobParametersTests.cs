using System.Text.Json;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Core.Tests.LiveTv;

/// <summary>Merge of queued <c>channel-schedule</c> requests per pair (work package m6-wave0, D136).</summary>
public sealed class ChannelScheduleJobParametersTests
{
    private static readonly DateTimeOffset Early = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Late = new(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);

    private static readonly ChannelScheduleJobParameters Extend = new(ChannelScheduleOperation.Extend);
    private static readonly ChannelScheduleJobParameters Reset = new(ChannelScheduleOperation.Reset);
    private static readonly ChannelScheduleJobParameters Recompute = new(ChannelScheduleOperation.Recompute);
    private static readonly ChannelScheduleJobParameters RebuildEarly = new(ChannelScheduleOperation.RebuildFrom, Early);
    private static readonly ChannelScheduleJobParameters RebuildLate = new(ChannelScheduleOperation.RebuildFrom, Late);

    public static TheoryData<string, string, ChannelScheduleOperation, DateTimeOffset?> Pairs() => new()
    {
        { "reset", "extend", ChannelScheduleOperation.Reset, null },
        { "reset", "rebuild-early", ChannelScheduleOperation.Reset, null },
        { "reset", "recompute", ChannelScheduleOperation.Reset, null },
        { "reset", "reset", ChannelScheduleOperation.Reset, null },
        { "rebuild-late", "rebuild-early", ChannelScheduleOperation.RebuildFrom, Early },
        { "rebuild-early", "rebuild-late", ChannelScheduleOperation.RebuildFrom, Early },
        { "rebuild-late", "extend", ChannelScheduleOperation.RebuildFrom, Late },
        { "rebuild-late", "recompute", ChannelScheduleOperation.RebuildFrom, Late },
        { "extend", "recompute", ChannelScheduleOperation.Extend, null },
        { "extend", "extend", ChannelScheduleOperation.Extend, null },
        { "recompute", "recompute", ChannelScheduleOperation.Recompute, null },
    };

    private static ChannelScheduleJobParameters Named(string name) => name switch
    {
        "extend" => Extend,
        "reset" => Reset,
        "recompute" => Recompute,
        "rebuild-early" => RebuildEarly,
        "rebuild-late" => RebuildLate,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Merge_per_pair_in_both_orders(string first, string second, ChannelScheduleOperation operation, DateTimeOffset? at)
    {
        var expected = new ChannelScheduleJobParameters(operation, at);

        Assert.Equal(expected, ChannelScheduleJobParameters.Merge(Named(first), Named(second)));
        Assert.Equal(expected, ChannelScheduleJobParameters.Merge(Named(second), Named(first)));
    }

    [Fact]
    public void The_registered_merge_reads_and_writes_the_job_json()
    {
        var queued = JsonSerializer.Serialize(RebuildLate, JobJson.Options);
        var incoming = JsonSerializer.Serialize(RebuildEarly, JobJson.Options);

        var json = JobKinds.MergeWhileQueued[JobKinds.ChannelSchedule](queued, incoming);

        Assert.Equal("""{"operation":"RebuildFrom","at":"2026-12-01T10:00:00+00:00"}""", json);
    }

    [Fact]
    public void Channel_schedule_merges_while_queued_and_is_not_one_per_target_or_startable()
    {
        Assert.Contains(JobKinds.ChannelSchedule, JobKinds.All);
        Assert.True(JobKinds.MergeWhileQueued.ContainsKey(JobKinds.ChannelSchedule));
        Assert.DoesNotContain(JobKinds.ChannelSchedule, JobKinds.OnePerTarget);
        Assert.DoesNotContain(JobKinds.ChannelSchedule, JobKinds.StartableByAdmin);
    }

    [Fact]
    public void A_request_becomes_a_job_on_the_channel_and_rebuild_needs_a_time()
    {
        var channel = Guid.CreateVersion7();

        var request = ChannelScheduleJobParameters.For(new ChannelScheduleRequest(channel, ChannelScheduleOperation.Extend, Early));

        Assert.Equal((JobKinds.ChannelSchedule, JobTargetTypes.Channel, (Guid?)channel), (request.Kind, request.TargetType, request.TargetId));
        Assert.Equal("""{"operation":"Extend","at":null}""", request.Parameters);
        Assert.Throws<ArgumentException>(() => ChannelScheduleJobParameters.For(new ChannelScheduleRequest(channel, ChannelScheduleOperation.RebuildFrom)));
    }
}
