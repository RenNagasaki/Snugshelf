using Microsoft.Extensions.Configuration;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Tests;

public sealed class SettingsLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snugshelf-settings-" + Guid.NewGuid().ToString("N"));

    public SettingsLoaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Mit Connection-String, damit der Standard-Provider Postgres gültig ist, außer <paramref name="withDatabase"/> ist false.</summary>
    private static SettingsLoadResult Load(Dictionary<string, string?> values, string? tz = null, bool withDatabase = true)
    {
        if (withDatabase)
            values.TryAdd("Database:ConnectionString", "Host=db");
        return SettingsLoader.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), tz ?? string.Empty);
    }

    private string SecretFile(string content)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Defaults_are_valid_and_match_the_table()
    {
        // Postgres ist Standard und braucht den Connection-String (Load setzt ihn), sonst sind alle Standardwerte gültig.
        var result = Load([]);

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        var s = result.Settings!;
        Assert.Equal(8420, s.Http.Port);
        Assert.Equal("0.0.0.0", s.Http.BindAddress);
        Assert.Equal("postgres", s.Database.Provider);
        Assert.Equal(Path.GetFullPath("/config"), s.Paths.Config);
        Assert.Equal(Path.Combine(Path.GetFullPath("/config"), "data", "snugshelf.db"), s.Database.SqlitePath);
        Assert.Equal(Path.Combine(Path.GetFullPath("/config"), "backups"), s.Backup.Path);
        Assert.Equal(30, s.Auth.RefreshReuseSeconds);
        Assert.Equal("0 3 * * *", s.Jobs.NightlyCron);
        Assert.Equal(14, s.Logging.RetentionDays);
        Assert.Equal(5, s.Transcode.SegmentsAhead);
        Assert.Equal(120, s.Transcode.KeepBehindSeconds);
        Assert.Equal(10, s.Playback.StallSeconds);
        Assert.Equal(TimeZoneInfo.Utc, result.TimeZone);
    }

    [Theory]
    [InlineData("Transcode:SegmentsAhead", "1")]
    [InlineData("Transcode:SegmentsAhead", "31")]
    [InlineData("Transcode:KeepBehindSeconds", "29")]
    [InlineData("Transcode:KeepBehindSeconds", "601")]
    [InlineData("Playback:StallSeconds", "4")]
    [InlineData("Playback:StallSeconds", "61")]
    public void Playback_settings_out_of_range_are_errors(string key, string value)
    {
        var result = Load(new() { [key] = value });

        var error = Assert.Single(result.Errors);
        Assert.StartsWith(key + ":", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rate_limits_default_to_the_table_and_are_settable_per_policy()
    {
        var defaults = Load([]).Settings!.Http.RateLimits;
        Assert.Equal([10, 300, 3000, 60, 120, 10], defaults.ByName().Select(p => p.Policy.PermitLimit));

        // Gleicher Schlüssel wie SNUGSHELF__Http__RateLimits__Api__PermitLimit bzw. "Http": { "RateLimits": … } in settings.json.
        var result = Load(new() { ["Http:RateLimits:Api:PermitLimit"] = "5000", ["Http:RateLimits:Auth:PermitLimit"] = "50" });

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(5000, result.Settings!.Http.RateLimits.Api.PermitLimit);
        Assert.Equal(50, result.Settings.Http.RateLimits.Auth.PermitLimit);
        Assert.Equal(3000, result.Settings.Http.RateLimits.Media.PermitLimit);
    }

    [Theory]
    [InlineData("Auth", "0")]
    [InlineData("Api", "-1")]
    [InlineData("Media", "1000001")]
    [InlineData("Hooks", "0")]
    [InlineData("Search", "0")]
    [InlineData("Report", "1000001")]
    public void Rate_limit_out_of_range_is_an_error(string policy, string value)
    {
        var key = $"Http:RateLimits:{policy}:PermitLimit";
        var result = Load(new() { [key] = value });

        var error = Assert.Single(result.Errors);
        Assert.StartsWith(key + ":", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rate_limit_that_is_no_number_is_an_error()
    {
        var result = Load(new() { ["Http:RateLimits:Api:PermitLimit"] = "viel" });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Http:RateLimits:Api:PermitLimit", StringComparison.Ordinal));
    }

    [Fact]
    public void Postgres_without_connection_string_names_both_ways_and_does_not_fall_back()
    {
        var result = Load([], withDatabase: false);

        var error = Assert.Single(result.Errors);
        Assert.StartsWith("Database:ConnectionString:", error, StringComparison.Ordinal);
        Assert.Contains("Database:Provider=sqlite", error, StringComparison.Ordinal);
        Assert.Contains("ConnectionString_FILE", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Sqlite_needs_no_connection_string()
    {
        var result = Load(new() { ["Database:Provider"] = "SQLite" }, withDatabase: false);

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal("sqlite", result.Settings!.Database.Provider);
    }

    [Fact]
    public void Paths_below_config_follow_a_moved_config_folder()
    {
        var result = Load(new() { ["Paths:Config"] = "/srv/snug" });

        Assert.Equal(Path.Combine(Path.GetFullPath("/srv/snug"), "backups"), result.Settings!.Backup.Path);
        Assert.Equal(Path.Combine(Path.GetFullPath("/srv/snug"), "data", "snugshelf.db"), result.Settings.Database.SqlitePath);
    }

    [Fact]
    public void File_suffix_reads_the_secret_without_trailing_newline()
    {
        var result = Load(new()
        {
            ["Setup:AdminUser"] = "admin",
            ["Setup:AdminPassword_FILE"] = SecretFile("pass word\n"),
            ["Import:Plex:Token_FILE"] = SecretFile("plex-token\r\n"),
        });

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal("pass word", result.Settings!.Setup.AdminPassword);
        Assert.Equal("plex-token", result.Settings.Import.Plex.Token);
    }

    [Fact]
    public void File_suffix_and_direct_value_together_is_an_error()
    {
        var result = Load(new() { ["Setup:Token"] = "a", ["Setup:Token_FILE"] = SecretFile("b") });

        Assert.Contains(result.Errors, e => e.StartsWith("Setup:Token:", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_secret_file_is_an_error_without_its_content()
    {
        var result = Load(new() { ["Metrics:Token_FILE"] = Path.Combine(_dir, "missing") });

        var error = Assert.Single(result.Errors);
        Assert.StartsWith("Metrics:Token_FILE:", error, StringComparison.Ordinal);
    }

    [Fact]
    public void All_errors_are_reported_at_once()
    {
        var result = Load(new()
        {
            ["Http:Port"] = "0",
            ["Http:BindAddress"] = "localhost",
            ["Http:TrustedProxies"] = "10.0.0.0/8, not-a-net",
            ["Http:CorsOrigins"] = "https://ok.example, https://bad.example/path",
            ["Http:BaseUrl"] = "https://evil.example",
            ["Database:Provider"] = "mysql",
            ["Transcode:Hardware"] = "cuda",
            ["Jobs:NightlyCron"] = "every night",
            ["Playback:WatchedPercent"] = "101",
            ["Logging:MinimumLevel"] = "Chatty",
            ["Setup:AdminUser"] = "admin",
            ["Server:TimeZone"] = "Mars/Olympus",
        });

        Assert.False(result.IsValid);
        string[] keys =
        [
            "Http:Port", "Http:BindAddress", "Http:TrustedProxies", "Http:CorsOrigins", "Http:BaseUrl", "Database:Provider",
            "Transcode:Hardware", "Jobs:NightlyCron", "Playback:WatchedPercent", "Logging:MinimumLevel", "Setup:AdminUser",
            "Server:TimeZone",
        ];
        foreach (var key in keys)
            Assert.Contains(result.Errors, e => e.StartsWith(key + ":", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Errors, e => e.Contains("ok.example", StringComparison.Ordinal));
    }

    [Fact]
    public void Admin_from_settings_needs_a_valid_name_and_a_long_enough_password()
    {
        var result = Load(new() { ["Setup:AdminUser"] = "admin", ["Setup:AdminPassword"] = "short" });

        Assert.Contains(result.Errors, e => e.StartsWith("Setup:AdminPassword:", StringComparison.Ordinal));
        Assert.True(Load(new() { ["Setup:AdminUser"] = "admin", ["Setup:AdminPassword"] = "long enough" }).IsValid);
    }

    [Fact]
    public void Value_that_cannot_be_converted_is_an_error()
    {
        var result = Load(new() { ["Http:Port"] = "abc" });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Http:Port", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/snugshelf/", "/snugshelf")]
    [InlineData(" /a/b ", "/a/b")]
    [InlineData("", null)]
    public void Base_url_is_normalized(string input, string? expected)
    {
        var result = Load(new() { ["Http:BaseUrl"] = input });

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(expected, result.Settings!.Http.BaseUrl);
    }

    [Theory]
    [InlineData("//evil.example")]
    [InlineData("/a/../b")]
    [InlineData("snugshelf")]
    public void Base_url_must_be_a_plain_path(string input) =>
        Assert.Contains(Load(new() { ["Http:BaseUrl"] = input }).Errors, e => e.StartsWith("Http:BaseUrl:", StringComparison.Ordinal));

    [Theory]
    [InlineData(null, "Europe/Berlin", "Europe/Berlin")]
    [InlineData(null, ":Europe/Berlin", "Europe/Berlin")]
    [InlineData("America/New_York", "Europe/Berlin", "America/New_York")]
    [InlineData(null, null, "UTC")]
    public void Time_zone_comes_from_setting_then_tz_then_utc(string? setting, string? tz, string expected)
    {
        var values = new Dictionary<string, string?>();
        if (setting is not null)
            values["Server:TimeZone"] = setting;

        var result = Load(values, tz);

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(expected, result.TimeZone!.Id);
    }

    [Fact]
    public void Unknown_tz_environment_is_an_error()
    {
        var result = Load([], "Nowhere/Null");

        Assert.Contains(result.Errors, e => e.StartsWith("TZ:", StringComparison.Ordinal));
    }

    [Fact]
    public void Networks_accept_addresses_and_cidr()
    {
        var result = Load(new() { ["Http:TrustedProxies"] = "10.0.0.0/8; 192.168.1.5, fd00::/8", ["Admin:AllowedNetworks"] = "::1" });

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
    }
}
