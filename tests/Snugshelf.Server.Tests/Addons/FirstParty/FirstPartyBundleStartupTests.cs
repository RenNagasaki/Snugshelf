using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Configuration;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Api;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Tests.Addons.FirstParty;

/// <summary>
/// The bundle check of the start (work package scope item 3): right after the configuration preflight and before the
/// database step, a bundle with packages but no key or an unparsable key ends the start with 78 and a log line naming
/// the key file. The provider has no database services, so reaching the database step throws for the missing settings.
/// </summary>
public sealed class FirstPartyBundleStartupTests : IDisposable
{
    private readonly BundleFolder _folder = new();
    private readonly CapturingLoggerProvider _logs = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    private ServiceProvider Services()
    {
        var settings = SettingsLoader.Load(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = "Host=db",
            ["Paths:Config"] = Path.Combine(_folder.Root, "config"),
            ["Paths:Cache"] = Path.Combine(_folder.Root, "cache"),
            ["Paths:Transcode"] = Path.Combine(_folder.Root, "transcode"),
        }).Build(), string.Empty);
        return new ServiceCollection()
            .AddLogging(l => l.AddProvider(_logs))
            .AddSingleton(settings)
            .AddSingleton<ISystemInfo, SystemInfo>()
            .AddSingleton<IFirstPartyBundle>(new FirstPartyBundle(_folder.Bundle, NullLogger<FirstPartyBundle>.Instance))
            .BuildServiceProvider();
    }

    [Fact]
    public async Task Packages_without_a_key_end_the_start_with_78_before_the_database_step()
    {
        _folder.WritePackage("fixture.snugaddon", "snugshelf.fixture", "1.0.0");
        await using var services = Services();

        var code = await StartupSequence.RunAsync(services, Ct);

        Assert.Equal(ExitCodes.Config, code);
        var keyFile = Path.Combine(_folder.Bundle, FirstPartyBundle.KeyFile);
        Assert.Contains(_logs.Lines, l => l.Level == LogLevel.Critical
            && l.Message == $"Startup aborted: first-party bundle file {keyFile}: The first-party bundle has packages but no key file {keyFile}.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unparsable_key_ends_the_start_with_78(bool withPackage)
    {
        Directory.CreateDirectory(_folder.Bundle);
        File.WriteAllText(Path.Combine(_folder.Bundle, FirstPartyBundle.KeyFile), "MCowBQYDK2VwAyEA");
        if (withPackage)
            _folder.WritePackage("fixture.snugaddon", "snugshelf.fixture", "1.0.0");
        await using var services = Services();

        var code = await StartupSequence.RunAsync(services, Ct);

        Assert.Equal(ExitCodes.Config, code);
        var keyFile = Path.Combine(_folder.Bundle, FirstPartyBundle.KeyFile);
        Assert.Contains(_logs.Lines, l => l.Level == LogLevel.Critical && l.Message.StartsWith($"Startup aborted: first-party bundle file {keyFile}: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_bundle_with_skipped_files_lets_the_start_go_on_to_the_database_step()
    {
        _folder.WriteKey(BundleFolder.KeyOne);
        _folder.WritePackage("one.snugaddon", "snugshelf.fixture", "1.0.0");
        _folder.WritePackage("two.snugaddon", "snugshelf.fixture", "1.1.0");
        _folder.WritePackage("third.snugaddon", "org.example.third", "1.0.0");
        await using var services = Services();

        var reached = await Assert.ThrowsAsync<InvalidOperationException>(() => StartupSequence.RunAsync(services, Ct));

        Assert.Contains(nameof(SnugshelfSettings), reached.Message, StringComparison.Ordinal);
        Assert.Equal(3, (await services.GetRequiredService<IFirstPartyBundle>().ReadAsync(Ct)).Invalid.Count);
        Assert.DoesNotContain(_logs.Lines, l => l.Level == LogLevel.Critical);
    }

    [Fact]
    public async Task An_empty_bundle_lets_the_start_go_on_to_the_database_step()
    {
        await using var services = Services();

        await Assert.ThrowsAsync<InvalidOperationException>(() => StartupSequence.RunAsync(services, Ct));

        Assert.Same(FirstPartyBundleContents.Empty, await services.GetRequiredService<IFirstPartyBundle>().ReadAsync(Ct));
    }

    private sealed record LogLine(LogLevel Level, string Message);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogLine> _lines = new();

        public IReadOnlyList<LogLine> Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Logger(_lines);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<LogLine> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue(new LogLine(logLevel, formatter(state, exception)));
        }
    }
}
