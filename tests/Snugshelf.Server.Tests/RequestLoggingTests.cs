using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Core;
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
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Hält jedes Log-Event auf, bis der Test es freigibt. Nach <c>context.Abort()</c> kehrt der Client des TestServers
    /// sofort zurück, die Request-Zeile schreibt Serilog erst danach: So liegt dieser Ablauf in jedem Lauf vor.
    /// </summary>
    private sealed class GatedSink(CapturingSink inner, Task gate) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            gate.Wait(Ct);
            inner.Emit(logEvent);
        }
    }

    private static async Task<LogEvent> RequestAsync(bool clientAborted, bool startResponse)
    {
        var sink = new CapturingSink();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Ohne Abbruch wartet der Client auf das Ende der Pipeline, eine Sperre bis danach hielte beide fest.
        if (!clientAborted)
            gate.SetResult();
        using var logger = new LoggerConfiguration().MinimumLevel.Verbose()
            .WriteTo.Sink(new GatedSink(sink, gate.Task)).CreateLogger();
        var pipelineDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
                    app.Use(async (context, next) =>
                    {
                        context.RequestAborted = aborted.Token;
                        try
                        {
                            await next(context);
                        }
                        finally
                        {
                            pipelineDone.TrySetResult();
                        }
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

        // Der TestServer wartet beim Stoppen nicht auf laufende Requests, die Zeile steht erst nach dem Ende der Pipeline.
        gate.TrySetResult();
        await pipelineDone.Task.WaitAsync(Ct);
        await host.StopAsync(Ct);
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
