using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Http;

/// <summary>
/// Startschritt 14 im echten Host (M0 T9): eigenes TLS wird nach den Schlüsseln geladen, ein unbrauchbares Zertifikat
/// beendet den Start mit Exit-Code 66 vor dem Port. Unabhängig vom Provider, deshalb nur mit SQLite.
/// </summary>
public sealed class TlsStartupTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Valid_certificate_is_loaded_in_step_14()
    {
        using var db = await TestDatabase.CreateAsync(DatabaseKind.Sqlite, postgres, Ct);
        var (certificate, key) = WriteCertificate(db.Root);

        await using var host = await db.StartHostAsync(Ct, ("Http:CertificatePath", certificate), ("Http:CertificateKeyPath", key));

        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        Assert.NotNull(host.Services.GetRequiredService<TlsCertificateStore>().Current);
    }

    [Fact]
    public async Task Unusable_certificate_aborts_the_start_with_exit_code_66()
    {
        using var db = await TestDatabase.CreateAsync(DatabaseKind.Sqlite, postgres, Ct);
        var (certificate, _) = WriteCertificate(db.Root);
        await File.WriteAllTextAsync(certificate, "not a certificate", Ct);

        await using var host = await db.StartHostAsync(Ct, ("Http:CertificatePath", certificate));

        Assert.Equal(ExitCodes.CertificateUnusable, host.ExitCode);
        Assert.Contains("Http:CertificatePath", host.Messages, StringComparison.Ordinal);
    }

    private static (string Certificate, string Key) WriteCertificate(string root)
    {
        var dir = Path.Combine(root, "tls");
        Directory.CreateDirectory(dir);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=snugshelf-test", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var certificatePath = Path.Combine(dir, "tls-cert.pem");
        var keyPath = Path.Combine(dir, "tls-key.pem");
        File.WriteAllText(certificatePath, certificate.ExportCertificatePem());
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
        return (certificatePath, keyPath);
    }
}
