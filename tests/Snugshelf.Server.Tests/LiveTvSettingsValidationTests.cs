using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Section <c>LiveTv</c> (LIVE_TV "Settings"): defaults, one valid boundary and one invalid value per key class; an invalid
/// value aborts start step 1 with exit 78 and names the key.
/// </summary>
public sealed class LiveTvSettingsValidationTests
{
    private static SettingsLoadResult Load(Dictionary<string, string?> values)
    {
        values.TryAdd("Database:ConnectionString", "Host=db");
        return SettingsLoader.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), string.Empty);
    }

    private static int Preflight(SettingsLoadResult result)
    {
        using var services = new ServiceCollection().AddLogging().AddSingleton(result).BuildServiceProvider();
        return StartupSequence.RunPreflight(services);
    }

    private static void AssertRejected(Dictionary<string, string?> values, string key)
    {
        var result = Load(values);

        Assert.Equal(ExitCodes.Config, Preflight(result));
        var error = Assert.Single(result.Errors);
        Assert.StartsWith(key + ":", error, StringComparison.Ordinal);
    }

    private static void AssertAccepted(Dictionary<string, string?> values)
    {
        var result = Load(values);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
    }

    [Fact]
    public void Defaults_match_the_table()
    {
        var result = Load([]);

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        var live = result.Settings!.LiveTv;
        Assert.Equal((48, 0, 18, 3, 60), (live.HorizonHours, live.MaxActiveChannels, live.AheadSeconds, live.LeadSeconds, live.IdleSeconds));
        Assert.Equal((6, 6, 2, 10, 120), (live.SegmentSeconds, live.WindowSegments, live.KeepSegments, live.PreloadLeadSeconds, live.PreloadTimeoutSeconds));
        Assert.Null(live.DefaultTimeZone);
        Assert.True(live.Loudnorm);
        Assert.Equal(
            [("1080p", 1920, 1080, 25, 8_000_000L), ("720p", 1280, 720, 25, 3_500_000L)],
            live.Profiles.Select(p => (p.Key, p.Width, p.Height, p.Fps, p.VideoBitrate)));
    }

    [Theory]
    [InlineData("LiveTv:HorizonHours", "6", "5")]
    [InlineData("LiveTv:HorizonHours", "168", "169")]
    [InlineData("LiveTv:MaxActiveChannels", "0", "-1")]
    [InlineData("LiveTv:MaxActiveChannels", "64", "65")]
    [InlineData("LiveTv:AheadSeconds", "6", "5")]
    [InlineData("LiveTv:AheadSeconds", "60", "61")]
    [InlineData("LiveTv:LeadSeconds", "1", "0")]
    [InlineData("LiveTv:LeadSeconds", "30", "31")]
    [InlineData("LiveTv:IdleSeconds", "10", "9")]
    [InlineData("LiveTv:IdleSeconds", "600", "601")]
    [InlineData("LiveTv:SegmentSeconds", "2", "1")]
    [InlineData("LiveTv:SegmentSeconds", "10", "11")]
    [InlineData("LiveTv:WindowSegments", "3", "2")]
    [InlineData("LiveTv:WindowSegments", "30", "31")]
    [InlineData("LiveTv:KeepSegments", "0", "-1")]
    [InlineData("LiveTv:KeepSegments", "30", "31")]
    [InlineData("LiveTv:PreloadLeadSeconds", "3", "2")]
    [InlineData("LiveTv:PreloadLeadSeconds", "60", "61")]
    [InlineData("LiveTv:PreloadTimeoutSeconds", "30", "29")]
    [InlineData("LiveTv:PreloadTimeoutSeconds", "600", "601")]
    public void Ranges_accept_the_boundary_and_reject_one_beyond(string key, string boundary, string beyond)
    {
        AssertAccepted(new() { [key] = boundary });
        AssertRejected(new() { [key] = beyond }, key);
    }

    [Fact]
    public void Default_time_zone_takes_an_iana_id_or_empty_and_rejects_an_unknown_one()
    {
        AssertAccepted(new() { ["LiveTv:DefaultTimeZone"] = "Europe/Berlin" });
        AssertAccepted(new() { ["LiveTv:DefaultTimeZone"] = "" });
        AssertRejected(new() { ["LiveTv:DefaultTimeZone"] = "Mars/Olympus_Mons" }, "LiveTv:DefaultTimeZone");
    }

    [Fact]
    public void Configured_profiles_replace_the_defaults()
    {
        var result = Load(Profiles(("sd", 720, 576, 25, 1_500_000)));

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        var profile = Assert.Single(result.Settings!.LiveTv.Profiles);
        Assert.Equal(("sd", 720, 576, 25, 1_500_000L), (profile.Key, profile.Width, profile.Height, profile.Fps, profile.VideoBitrate));
    }

    [Fact]
    public void Profiles_allow_eight_entries_and_reject_nine()
    {
        AssertAccepted(Profiles([.. Enumerable.Range(0, LiveTvSettings.MaxProfiles).Select(Numbered)]));
        AssertRejected(Profiles([.. Enumerable.Range(0, LiveTvSettings.MaxProfiles + 1).Select(Numbered)]), "LiveTv:Profiles");
    }

    [Theory]
    [InlineData("Width", "0")]
    [InlineData("Height", "-1")]
    [InlineData("Fps", "0")]
    [InlineData("VideoBitrate", "0")]
    public void Profile_values_must_be_positive(string field, string value)
    {
        var values = Profiles(("hd", 1, 1, 1, 1));
        AssertAccepted(new(values));
        values[$"LiveTv:Profiles:0:{field}"] = value;
        AssertRejected(values, $"LiveTv:Profiles:0:{field}");
    }

    [Theory]
    [InlineData("")]
    [InlineData("shift")]
    [InlineData("hd/1")]
    [InlineData("abcdefghijklmnopqrstuvwxyz1234567")]
    public void Profile_keys_must_be_url_segments_and_not_reserved(string key)
    {
        AssertAccepted(Profiles(("abcdefghijklmnopqrstuvwxyz123456", 1, 1, 1, 1), ("a-b_C9", 1, 1, 1, 1)));
        AssertRejected(Profiles((key, 1, 1, 1, 1)), "LiveTv:Profiles:0:Key");
    }

    [Fact]
    public void Profile_keys_must_be_unique()
    {
        AssertRejected(Profiles(("hd", 1, 1, 1, 1), ("hd", 2, 2, 2, 2)), "LiveTv:Profiles:1:Key");
    }

    private static (string, int, int, int, long) Numbered(int i) => ($"p{i}", 640, 360, 25, 1_000_000);

    private static Dictionary<string, string?> Profiles(params (string Key, int Width, int Height, int Fps, long VideoBitrate)[] profiles)
    {
        var values = new Dictionary<string, string?>();
        for (var i = 0; i < profiles.Length; i++)
        {
            var (name, width, height, fps, bitrate) = profiles[i];
            values[$"LiveTv:Profiles:{i}:Key"] = name;
            values[$"LiveTv:Profiles:{i}:Width"] = width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            values[$"LiveTv:Profiles:{i}:Height"] = height.ToString(System.Globalization.CultureInfo.InvariantCulture);
            values[$"LiveTv:Profiles:{i}:Fps"] = fps.ToString(System.Globalization.CultureInfo.InvariantCulture);
            values[$"LiveTv:Profiles:{i}:VideoBitrate"] = bitrate.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return values;
    }
}
