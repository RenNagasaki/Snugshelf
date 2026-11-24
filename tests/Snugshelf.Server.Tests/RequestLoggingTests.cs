using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Hosting;
using Snugshelf.Server.Logging;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Request-Log bei einem Abbruch durch den Client (<see cref="RequestLogging.IgnoreClientAbortAsync"/>): hls.js bricht
/// beim Scrubben wartende Segment-Requests ab, das stand vorher als Error mit 500 im Log (Geräte-Spike iOS, 2026-11-24).
/// </summary>
public sealed class RequestLoggingTests
{
    private static async Task<LogEvent> RequestAsync(bool clientAborted, bool startResponse)
    {
        var sink = new CapturingSink();
        using var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        using var aborted = new CancellationTokenSource();
        if (clientAborted)
            await aborted.CancelAsync();

        using var host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(s => s
                    .AddSingleton<Serilog.ILogger>(logger)
                    .AddSingleton(new DiagnosticContext(logger)))
                .Configure(app =>
                {
                    // Wie Kestrel nach einem Verbindungsabbruch: RequestAborted ist ausgelöst.
                    app.Use((context, next) =>
                    {
                        context.RequestAborted = aborted.Token;
                        return next(context);
                    });
                    app.UseStatusCodePages();
                    app.UseSnugshelfRequestLogging();
                    app.Run(async context =>
                    {
                        if (startResponse)
                            await context.Response.StartAsync();
                        throw new OperationCanceledException();
                    });
                }))
            .StartAsync();

        try
        {
            using var client = host.GetTestClient();
            using var response = await client.GetAsync(new Uri("/api/v1/stream/segment.m4s", UriKind.Relative));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            // Abgebrochene Verbindung bzw. die durchgereichte Ausnahme: hier zählt nur das Log.
        }

        await host.StopAsync();
        return Assert.Single(sink.Events, e => e.MessageTemplate.Text.StartsWith("HTTP ", StringComparison.Ordinal));
    }

    private static string StatusCode(LogEvent e) => e.Properties["StatusCode"].ToString();

    [Fact]
    public async Task Client_abort_before_the_response_logs_499_as_information()
    {
        var e = await RequestAsync(clientAborted: true, startResponse: false);
        Assert.Equal(LogEventLevel.Information, e.Level);
        Assert.Equal("499", StatusCode(e));
        Assert.Null(e.Exception);
    }

    [Fact]
    public async Task Client_abort_after_the_response_started_logs_the_sent_status_as_information()
    {
        var e = await RequestAsync(clientAborted: true, startResponse: true);
        Assert.Equal(LogEventLevel.Information, e.Level);
        Assert.Equal("200", StatusCode(e));
    }

    [Fact]
    public async Task Cancellation_without_client_abort_stays_an_error()
    {
        var e = await RequestAsync(clientAborted: false, startResponse: false);
        Assert.Equal(LogEventLevel.Error, e.Level);
        Assert.IsAssignableFrom<OperationCanceledException>(e.Exception);
    }
}
