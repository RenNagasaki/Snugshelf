using Serilog;
using Serilog.Core;
using Serilog.Events;
using Snugshelf.Server.Logging;

namespace Snugshelf.Server.Tests;

/// <summary>Stufen je Kategorie aus <see cref="LoggingSetup.ApplyLevels"/> (D70).</summary>
public sealed class LogLevelTests
{
    private static List<LogEvent> Emit(LogEventLevel minimum, string category, LogEventLevel level)
    {
        var sink = new CapturingSink();
        using (var logger = LoggingSetup.ApplyLevels(new LoggerConfiguration(), minimum).WriteTo.Sink(sink).CreateLogger())
            logger.ForContext(Constants.SourceContextPropertyName, category).Write(level, "Executed DbCommand");
        return [.. sink.Events];
    }

    [Theory]
    [InlineData(LogEventLevel.Information, LogEventLevel.Information, false)]
    [InlineData(LogEventLevel.Information, LogEventLevel.Warning, true)]
    [InlineData(LogEventLevel.Information, LogEventLevel.Error, true)]
    [InlineData(LogEventLevel.Debug, LogEventLevel.Information, true)]
    [InlineData(LogEventLevel.Debug, LogEventLevel.Debug, true)]
    [InlineData(LogEventLevel.Verbose, LogEventLevel.Verbose, true)]
    [InlineData(LogEventLevel.Error, LogEventLevel.Warning, false)]
    [InlineData(LogEventLevel.Error, LogEventLevel.Error, true)]
    public void Sql_commands_log_from_warning_unless_the_minimum_is_debug(LogEventLevel minimum, LogEventLevel level, bool logged) =>
        Assert.Equal(logged, Emit(minimum, LoggingSetup.SqlCommandCategory, level).Count == 1);

    [Fact]
    public void Other_categories_keep_the_minimum_level() =>
        Assert.Single(Emit(LogEventLevel.Information, "Snugshelf.Server.Jobs.JobScheduler", LogEventLevel.Information));
}
