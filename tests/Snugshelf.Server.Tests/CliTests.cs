using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Tests;

public sealed class CliTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--urls", "x" }, false)]
    [InlineData(new[] { "healthcheck" }, true)]
    [InlineData(new[] { "admin", "list" }, true)]
    public void First_argument_without_dash_is_a_command(string[] args, bool expected) =>
        Assert.Equal(expected, CliDispatcher.IsCommand(args));

    [Theory]
    [InlineData("admin")]
    [InlineData("keys")]
    [InlineData("db")]
    [InlineData("db restore")]
    [InlineData("db migrate")]
    [InlineData("bogus")]
    public async Task Unavailable_or_unknown_commands_fail_with_usage_code(string command)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliDispatcher.RunAsync(command.Split(' '), output, error, Ct);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains(command, error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, null, "http://127.0.0.1:8420/health/live")]
    [InlineData("9000", "::", null, "http://[::1]:9000/health/live")]
    [InlineData("8443", "10.1.2.3", "/certs/tls.pem", "https://10.1.2.3:8443/health/live")]
    public void Healthcheck_targets_the_local_endpoint(string? port, string? bind, string? cert, string expected)
    {
        var values = new List<(string, string)>();
        if (port is not null) values.Add(("Http:Port", port));
        if (bind is not null) values.Add(("Http:BindAddress", bind));
        if (cert is not null) values.Add(("Http:CertificatePath", cert));

        Assert.True(HealthcheckCommand.TryBuildUri(Config([.. values]), out var uri, out _));
        Assert.Equal(expected, uri.ToString());
    }

    /// <summary>Fertig-Kriterium T5: <c>healthcheck</c> ohne Host, nur ein HTTP-Aufruf gegen den laufenden Server.</summary>
    [Theory]
    [InlineData("200 OK", ExitCodes.Ok)]
    [InlineData("503 Service Unavailable", ExitCodes.Unhealthy)]
    public async Task Healthcheck_reports_the_status_of_the_local_server(string status, int expected)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = AnswerOnceAsync(listener, status, Ct);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await HealthcheckCommand.RunAsync(Config(("Http:Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture))), output, error, Ct);

        Assert.Equal(expected, code);
        Assert.Equal("GET /health/live HTTP/1.1", await server);
    }

    [Fact]
    public async Task Healthcheck_without_server_is_unhealthy()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await HealthcheckCommand.RunAsync(Config(("Http:Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture))), output, error, Ct);

        Assert.Equal(ExitCodes.Unhealthy, code);
        Assert.StartsWith("unhealthy:", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Healthcheck_with_broken_port_setting_is_unhealthy()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(ExitCodes.Unhealthy, await HealthcheckCommand.RunAsync(Config(("Http:Port", "x")), output, error, Ct));
    }

    /// <summary><c>db rebuild-playcounts</c> nimmt keine Argumente und steht in der Hilfe (Plan <c>m35-sources</c>).</summary>
    [Fact]
    public async Task Rebuild_playcounts_with_arguments_shows_the_usage()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliDispatcher.RunAsync(["db", "rebuild-playcounts", "--all"], output, error, Ct);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("rebuild-playcounts", error.ToString(), StringComparison.Ordinal);
    }

    private static async Task<string> AnswerOnceAsync(TcpListener listener, string status, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var requestLine = await reader.ReadLineAsync(ct) ?? string.Empty;
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(ct)))
        {
        }
        var response = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(response, ct);
        return requestLine;
    }
}
