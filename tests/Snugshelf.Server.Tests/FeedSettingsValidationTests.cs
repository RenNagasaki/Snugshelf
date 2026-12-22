using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Tests;

/// <summary>
/// <c>Feeds:FetchInterval</c> (decision 8 of plan <c>m8-ext-import-feeds</c>): default one hour, 15 minutes to 24 hours; a value
/// outside aborts start step 1 with exit 78 and names the key.
/// </summary>
public sealed class FeedSettingsValidationTests
{
    private const string Key = "Feeds:FetchInterval";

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

    [Fact]
    public void The_default_is_one_hour()
    {
        var result = Load([]);

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(TimeSpan.FromHours(1), result.Settings!.Feeds.FetchInterval);
    }

    [Theory]
    [InlineData("00:15:00", 0, 15, 0)]
    [InlineData("1.00:00:00", 24, 0, 0)]
    [InlineData("02:30:00", 2, 30, 0)]
    public void The_boundaries_and_values_between_are_accepted(string value, int hours, int minutes, int seconds)
    {
        var result = Load(new() { [Key] = value });

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(new TimeSpan(hours, minutes, seconds), result.Settings!.Feeds.FetchInterval);
    }

    [Theory]
    [InlineData("00:14:59", "must be between 00:15:00 and 1.00:00:00 (is 00:14:59).")]
    [InlineData("1.00:00:01", "must be between 00:15:00 and 1.00:00:00 (is 1.00:00:01).")]
    [InlineData("00:00:00", "must be between 00:15:00 and 1.00:00:00 (is 00:00:00).")]
    public void A_value_outside_aborts_the_start_with_the_config_exit_code(string value, string message)
    {
        var result = Load(new() { [Key] = value });

        Assert.Equal(ExitCodes.Config, Preflight(result));
        Assert.Equal($"{Key}: {message}", Assert.Single(result.Errors));
    }

    [Fact]
    public void A_value_that_is_no_time_span_aborts_the_start_and_names_the_key()
    {
        var result = Load(new() { [Key] = "hourly" });

        Assert.Equal(ExitCodes.Config, Preflight(result));
        Assert.Contains(Key, Assert.Single(result.Errors), StringComparison.Ordinal);
    }
}
