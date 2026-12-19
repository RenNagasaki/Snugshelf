using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Cli;

/// <summary>
/// <c>snugshelf healthcheck</c> (DEPLOYMENT, Docker-<c>HEALTHCHECK</c>): liest nur Port, Bind-Adresse und Schema aus der
/// Konfiguration, ruft <c>/health/live</c> mit 3 s Timeout auf und beendet sich. Health-Endpunkte liegen immer ohne
/// <c>Http:BaseUrl</c>. Bei https ohne Zertifikatsprüfung, denn das Zertifikat lautet auf den Hostnamen, nicht auf die Adresse.
/// </summary>
public static class HealthcheckCommand
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public static async Task<int> RunAsync(IConfiguration configuration, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (!TryBuildUri(configuration, out var uri, out var problem))
        {
            await error.WriteLineAsync($"unhealthy: {problem}").ConfigureAwait(false);
            return ExitCodes.Unhealthy;
        }

        using var handler = new SocketsHttpHandler { ConnectTimeout = Timeout };
#pragma warning disable CA5359 // Nur der eigene Server über die lokale Adresse, das Zertifikat lautet auf den Hostnamen.
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
#pragma warning restore CA5359
        using var client = new HttpClient(handler) { Timeout = Timeout };

        try
        {
            using var response = await client.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                await output.WriteLineAsync("healthy").ConfigureAwait(false);
                return ExitCodes.Ok;
            }
            await error.WriteLineAsync($"unhealthy: {uri} answered {(int)response.StatusCode}").ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            await error.WriteLineAsync($"unhealthy: {uri} not reachable ({e.Message})").ConfigureAwait(false);
        }
        return ExitCodes.Unhealthy;
    }

    internal static bool TryBuildUri(IConfiguration configuration, out Uri uri, out string problem)
    {
        uri = null!;
        var portText = configuration["Http:Port"];
        var port = 8420;
        if (!string.IsNullOrWhiteSpace(portText)
            && (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
        {
            problem = $"Http:Port '{portText}' is not a port.";
            return false;
        }

        var bindText = configuration["Http:BindAddress"];
        var bind = IPAddress.Any;
        if (!string.IsNullOrWhiteSpace(bindText) && !IPAddress.TryParse(bindText, out bind!))
        {
            problem = $"Http:BindAddress '{bindText}' is not an IP address.";
            return false;
        }

        var target = bind.Equals(IPAddress.Any) ? IPAddress.Loopback
            : bind.Equals(IPAddress.IPv6Any) ? IPAddress.IPv6Loopback
            : bind;
        var host = target.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{target}]" : target.ToString();
        var scheme = string.IsNullOrWhiteSpace(configuration["Http:CertificatePath"]) ? "http" : "https";
        uri = new Uri($"{scheme}://{host}:{port.ToString(CultureInfo.InvariantCulture)}/health/live");
        problem = string.Empty;
        return true;
    }
}
