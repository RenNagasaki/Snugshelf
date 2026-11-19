using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Tests;

/// <summary>Eigenes TLS (§11, M0 T9): Laden in Startschritt 14, Reload bei Dateiänderung, Timer <c>certificate-check</c>.</summary>
public sealed class TlsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snugshelf-tests", "tls-" + Guid.NewGuid().ToString("N"));
    private readonly string _certificatePath;
    private readonly string _keyPath;

    public TlsTests()
    {
        Directory.CreateDirectory(_dir);
        _certificatePath = Path.Combine(_dir, "tls-cert.pem");
        _keyPath = Path.Combine(_dir, "tls-key.pem");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Schreibt ein selbst signiertes Zertifikat samt Schlüssel als PEM und gibt den Fingerabdruck zurück.</summary>
    private string WriteCertificate(string name, DateTimeOffset? notAfter = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(Now.AddDays(-1), notAfter ?? Now.AddDays(90));
        File.WriteAllText(_certificatePath, certificate.ExportCertificatePem());
        File.WriteAllText(_keyPath, key.ExportPkcs8PrivateKeyPem());
        return certificate.Thumbprint;
    }

    private TlsCertificateStore CreateStore(TimeProvider? time = null, bool withKey = true)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "sqlite",
            ["Http:CertificatePath"] = _certificatePath,
            ["Http:CertificateKeyPath"] = withKey ? _keyPath : null,
        }).Build();
        var settings = SettingsLoader.Load(configuration, "UTC");
        Assert.True(settings.IsValid, string.Join(Environment.NewLine, settings.Errors));
        return new TlsCertificateStore(settings, time ?? TimeProvider.System, NullLogger<TlsCertificateStore>.Instance);
    }

    [Fact]
    public void Loads_pem_certificate_with_key()
    {
        var thumbprint = WriteCertificate("first");
        using var store = CreateStore();

        store.Load();

        Assert.True(store.Enabled);
        Assert.Equal(thumbprint, store.Current?.Thumbprint);
        Assert.True(store.Current?.HasPrivateKey);
    }

    [Fact]
    public void Missing_file_or_missing_key_stops_the_start()
    {
        using var missing = CreateStore();
        Assert.Throws<CertificateLoadException>(missing.Load);

        WriteCertificate("no-key");
        using var withoutKey = CreateStore(withKey: false);
        var error = Assert.Throws<CertificateLoadException>(withoutKey.Load);
        Assert.Contains("private key", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reload_picks_up_a_changed_file_and_keeps_the_old_one_when_broken()
    {
        WriteCertificate("first");
        using var store = CreateStore();
        store.Load();

        Assert.Equal(CertificateReload.Unchanged, store.ReloadIfChanged());

        var second = WriteCertificate("second");
        Assert.Equal(CertificateReload.Reloaded, store.ReloadIfChanged());
        Assert.Equal(second, store.Current?.Thumbprint);

        File.WriteAllText(_certificatePath, "-----BEGIN CERTIFICATE-----\nhalf");
        Assert.Equal(CertificateReload.Failed, store.ReloadIfChanged());
        Assert.Equal(second, store.Current?.Thumbprint);
        Assert.NotNull(store.LastReloadError);
    }

    [Fact]
    public async Task Watcher_reloads_without_the_timer()
    {
        WriteCertificate("first");
        using var store = CreateStore();
        store.Load();

        var second = WriteCertificate("second");

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (store.Current?.Thumbprint != second && DateTime.UtcNow < deadline)
            await Task.Delay(100, Ct);
        Assert.Equal(second, store.Current?.Thumbprint);
    }

    /// <summary>Echter Kestrel: Nach dem Austausch der Dateien bekommt ein neuer Handshake das neue Zertifikat, ohne Neustart.</summary>
    [Fact]
    public async Task Kestrel_serves_the_reloaded_certificate()
    {
        var first = WriteCertificate("first");
        using var store = CreateStore();
        store.Load();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(h => KestrelSetup.ConfigureHttps(h, store))));
        await using var app = builder.Build();
        app.MapGet("/", () => "ok");
        await app.StartAsync(Ct);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        Assert.Equal(first, await HandshakeThumbprintAsync(address));

        var second = WriteCertificate("second");
        store.ReloadIfChanged();

        Assert.Equal(second, await HandshakeThumbprintAsync(address));
    }

    private static async Task<string?> HandshakeThumbprintAsync(string address)
    {
        string? seen = null;
        // Je Aufruf ein eigener Handler, also eine neue Verbindung und ein neuer Handshake.
        using var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        {
            seen = certificate is null ? null : new X509Certificate2(certificate).Thumbprint;
            return true;
        };
        using var client = new HttpClient(handler);
        Assert.Equal("ok", await client.GetStringAsync(address, Ct));
        return seen;
    }

    [Fact]
    public async Task Notice_from_14_days_before_expiry_once_a_day_then_error_when_expired()
    {
        var time = new FakeTimeProvider(Now);
        WriteCertificate("expiring", notAfter: Now.AddDays(20));
        using var store = CreateStore(time);
        store.Load();
        var notices = new RecordingNotices();
        var timer = new CertificateCheckTimer(store, new ServiceCollection().AddSingleton<IAdminNotices>(notices).BuildServiceProvider(), time);

        await timer.RunAsync(Ct);
        Assert.Empty(notices.Raised);

        // Ablauf des Zertifikats: die Sekunde wird beim Erzeugen abgeschnitten, also gegen NotAfter rechnen.
        var notAfter = TlsCertificateStore.NotAfter(store.Current!);
        time.SetUtcNow(notAfter - TimeSpan.FromDays(14) - TimeSpan.FromMinutes(1));
        await timer.RunAsync(Ct);
        Assert.Empty(notices.Raised);

        time.Advance(TimeSpan.FromMinutes(2));
        await timer.RunAsync(Ct);
        var warning = Assert.Single(notices.Raised);
        Assert.Equal((AdminNoticeSeverity.Warning, CertificateCheckTimer.ExpiringCode), (warning.Severity, warning.Code));
        Assert.Contains("14 days", warning.Message, StringComparison.Ordinal);

        time.Advance(TimeSpan.FromHours(1));
        await timer.RunAsync(Ct);
        Assert.Single(notices.Raised);

        time.Advance(TimeSpan.FromDays(1));
        await timer.RunAsync(Ct);
        Assert.Equal(2, notices.Raised.Count);

        time.SetUtcNow(notAfter + TimeSpan.FromDays(2));
        await timer.RunAsync(Ct);
        Assert.Equal(AdminNoticeSeverity.Error, notices.Raised[^1].Severity);
        Assert.Contains("expired", notices.Raised[^1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timer_reloads_and_reports_a_broken_file()
    {
        var time = new FakeTimeProvider(Now);
        WriteCertificate("first");
        using var store = CreateStore(time);
        store.Load();
        var notices = new RecordingNotices();
        var timer = new CertificateCheckTimer(store, new ServiceCollection().AddSingleton<IAdminNotices>(notices).BuildServiceProvider(), time);

        File.WriteAllText(_keyPath, "garbage");
        await timer.RunAsync(Ct);

        var raised = Assert.Single(notices.Raised);
        Assert.Equal(CertificateCheckTimer.ReloadFailedCode, raised.Code);

        var second = WriteCertificate("second");
        await timer.RunAsync(Ct);
        Assert.Equal(second, store.Current?.Thumbprint);
    }

    [Fact]
    public async Task Without_own_tls_the_timer_does_nothing()
    {
        var settings = SettingsLoader.Load(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Database:Provider"] = "sqlite" }).Build(), "UTC");
        using var store = new TlsCertificateStore(settings, TimeProvider.System, NullLogger<TlsCertificateStore>.Instance);
        var notices = new RecordingNotices();

        store.Load();
        await new CertificateCheckTimer(store, new ServiceCollection().AddSingleton<IAdminNotices>(notices).BuildServiceProvider(), TimeProvider.System).RunAsync(Ct);

        Assert.False(store.Enabled);
        Assert.Null(store.Current);
        Assert.Empty(notices.Raised);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private sealed class RecordingNotices : IAdminNotices
    {
        public List<(AdminNoticeSeverity Severity, string Code, string Message)> Raised { get; } = [];

        public Task<AdminNoticeView> RaiseAsync(AdminNoticeSeverity severity, string code, string scope, string message, CancellationToken cancellationToken)
        {
            Raised.Add((severity, code, message));
            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new AdminNoticeView(Guid.NewGuid(), severity, code, scope, message, 1, now, now, null, null));
        }
    }
}
