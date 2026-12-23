using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Tests.Decision;

/// <summary>The 400 <c>playback.profile_invalid</c> of a refused device profile keeps its English title and names the refused value in its server text (D173).</summary>
public sealed class DeviceProfileProblemTests
{
    [Fact]
    public void An_unknown_container_names_the_container()
    {
        var problem = new DeviceProfile(["mp4", "matroska,webm"]).Problem();

        Assert.Equal((400, PlaybackErrors.ProfileInvalid, "Unknown container 'matroska,webm'."), (problem!.Status, problem.Code, problem.Message));
        Assert.Equal("problems.playback.profile_invalid.container", problem.Text!.Key);
        Assert.Equal(new Dictionary<string, object?> { ["container"] = "matroska,webm" }, problem.Text.Arguments);
    }

    [Fact]
    public void A_too_long_list_names_the_limit()
    {
        var problem = new DeviceProfile([.. Enumerable.Repeat("mp4", DeviceProfile.MaxEntries + 1)]).Problem();

        Assert.Equal("problems.playback.profile_invalid.list_too_long", problem!.Text!.Key);
        Assert.Equal(32, problem.Text.Arguments!["max"]);
        Assert.Equal("At most 32 entries per list.", problem.Message);
    }

    [Fact]
    public void Null_codec_entries_are_refused_with_the_default_text()
    {
        var video = new DeviceProfile(Video: [null!]).Problem();
        var audio = new DeviceProfile(Audio: [null!]).Problem();

        Assert.Equal((PlaybackErrors.ProfileInvalid, "Unknown video codec ''."), (video!.Code, video.Message));
        Assert.Null(video.Text);
        Assert.Equal((PlaybackErrors.ProfileInvalid, "Unknown audio codec '' or invalid maxChannels."), (audio!.Code, audio.Message));
        Assert.Null(audio.Text);
    }

    [Fact]
    public void A_valid_profile_has_no_problem_and_validate_returns_the_title()
    {
        Assert.Null(new DeviceProfile(["mp4"], MaxResolution: "1080p").Problem());
        Assert.Equal("Unknown maxResolution '4k'.", new DeviceProfile(MaxResolution: "4k").Validate());
    }
}
