using System.Text;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.Streaming.Tests.LiveTv.Runs.Plan;

/// <summary>Init identity (plan D-9) and the shift stream key (plan D-7); expectations computed independently with SHA-256.</summary>
public sealed class InitHashTests
{
    [Fact]
    public void Init_hash_is_the_first_16_hex_of_sha256_and_follows_the_bytes()
    {
        Assert.Equal("ba7816bf8f01cfea", InitHash.Of("abc"u8));
        Assert.Equal("ba7816bf8f01cfea", InitHash.Of(Encoding.ASCII.GetBytes("abc")));
        Assert.Equal("a52d159f262b2c6d", InitHash.Of("abd"u8));
    }

    [Fact]
    public void Shift_revision_hashes_viewer_and_instant_and_changes_with_the_instant()
    {
        var viewer = Guid.Parse("0190f0e4-b6a8-7c3e-9f1d-2a3b4c5d6e7f");
        var at = new DateTimeOffset(2026, 12, 2, 10, 0, 3, 250, TimeSpan.Zero);

        Assert.Equal("e5d078cfa5d7", ShiftRevision.Of(viewer, at));
        Assert.Equal("e5d078cfa5d7", ShiftRevision.Of(viewer, at.ToOffset(TimeSpan.FromHours(1))));
        Assert.Equal("43a2e334fed7", ShiftRevision.Of(viewer, at.AddMilliseconds(1)));
    }
}
