using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Http;

/// <summary>Zertifikat aus <c>Http:CertificatePath</c> nicht lesbar oder ohne privaten Schlüssel (Startschritt 14).</summary>
public sealed class CertificateLoadException(string message, Exception? inner = null) : Exception(message, inner);

public enum CertificateReload
{
    Unchanged,
    Reloaded,
    Failed,
}

/// <summary>
/// Eigenes TLS (§11): hält das aktuelle Zertifikat für Kestrel (<see cref="ServerCertificateSelector"/>, jeder Handshake
/// fragt neu). Geladen in Startschritt 14, danach neu geladen, sobald sich der Inhalt von Zertifikat oder Schlüssel
/// ändert: sofort über einen <see cref="FileSystemWatcher"/> auf den Ordnern, als Rückfall stündlich über den Timer
/// <c>certificate-check</c> (Watcher sind auf Netz-Dateisystemen und bei Kubernetes-Secrets per Symlink-Tausch
/// unzuverlässig). Verglichen wird ein Hash des Inhalts, nicht das Änderungsdatum. Ein kaputtes neues Zertifikat (z. B.
/// halb geschrieben) ersetzt das laufende nie.
/// Nimmt <see cref="SettingsLoadResult"/>, weil der OpenAPI-Export den Host ohne gültige Einstellungen baut.
/// </summary>
public sealed partial class TlsCertificateStore : IDisposable
{
    /// <summary>Wartezeit nach dem letzten Datei-Ereignis, damit Zertifikat und Schlüssel beide geschrieben sind.</summary>
    internal static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1);

    private readonly string? _certificatePath;
    private readonly string? _keyPath;
    private readonly string? _password;
    private readonly TimeProvider _time;
    private readonly ILogger<TlsCertificateStore> _logger;
    private readonly Lock _sync = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private ITimer? _debounce;
    private X509Certificate2? _current;
    private string? _stamp;

    public TlsCertificateStore(SettingsLoadResult settings, TimeProvider time, ILogger<TlsCertificateStore> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var http = settings.Settings?.Http;
        if (http?.UsesTls == true)
        {
            _certificatePath = Path.GetFullPath(http.CertificatePath!);
            _keyPath = string.IsNullOrWhiteSpace(http.CertificateKeyPath) ? null : Path.GetFullPath(http.CertificateKeyPath);
            _password = http.CertificatePassword;
        }
        _time = time;
        _logger = logger;
    }

    /// <summary>Eigenes TLS ist konfiguriert (<c>Http:CertificatePath</c>).</summary>
    public bool Enabled => _certificatePath is not null;

    public X509Certificate2? Current
    {
        get
        {
            lock (_sync)
                return _current;
        }
    }

    /// <summary>Letzter Fehler beim Neuladen, bis ein Laden gelingt.</summary>
    public string? LastReloadError { get; private set; }

    /// <summary>Für <c>HttpsConnectionAdapterOptions.ServerCertificateSelector</c>.</summary>
    public X509Certificate2? ServerCertificateSelector(Microsoft.AspNetCore.Connections.ConnectionContext? connection, string? serverName) => Current;

    /// <summary>Startschritt 14: lädt das Zertifikat und beginnt die Überwachung. Wirft <see cref="CertificateLoadException"/>.</summary>
    public void Load()
    {
        if (!Enabled)
            return;
        var (certificate, stamp) = Read();
        lock (_sync)
        {
            _current = certificate;
            _stamp = stamp;
        }
        LogLoaded(_logger, certificate.Subject, certificate.Thumbprint, NotAfter(certificate));
        StartWatching();
    }

    /// <summary>Lädt neu, wenn sich der Inhalt geändert hat. Scheitert das Laden, bleibt das bisherige Zertifikat.</summary>
    public CertificateReload ReloadIfChanged()
    {
        if (!Enabled)
            return CertificateReload.Unchanged;
        try
        {
            var stamp = Stamp();
            lock (_sync)
            {
                if (stamp == _stamp)
                    return CertificateReload.Unchanged;
            }
            var (certificate, newStamp) = Read();
            lock (_sync)
            {
                _current = certificate;
                _stamp = newStamp;
            }
            LastReloadError = null;
            LogReloaded(_logger, certificate.Subject, certificate.Thumbprint, NotAfter(certificate));
            return CertificateReload.Reloaded;
        }
        catch (Exception e) when (e is CertificateLoadException or IOException or UnauthorizedAccessException)
        {
            LastReloadError = e.Message;
            LogReloadFailed(_logger, e, e.Message);
            return CertificateReload.Failed;
        }
    }

    public static DateTimeOffset NotAfter(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
    }

    private (X509Certificate2 Certificate, string Stamp) Read()
    {
        string stamp;
        X509Certificate2 certificate;
        try
        {
            stamp = Stamp();
            certificate = LoadCertificate(_certificatePath!, _keyPath, _password);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new CertificateLoadException($"Http:CertificatePath: cannot load '{_certificatePath}': {e.Message}", e);
        }
        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();
            throw new CertificateLoadException(
                $"Http:CertificatePath: '{_certificatePath}' has no private key. Set Http:CertificateKeyPath (PEM) or use a PFX with key.");
        }
        return (certificate, stamp);
    }

    /// <summary>PFX/P12 mit Passwort, sonst PEM (Schlüssel in der Datei oder in <c>Http:CertificateKeyPath</c>).</summary>
    internal static X509Certificate2 LoadCertificate(string path, string? privateKeyPath, string? password)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".pfx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".p12", StringComparison.OrdinalIgnoreCase))
            return X509CertificateLoader.LoadPkcs12FromFile(path, password);
        if (string.IsNullOrWhiteSpace(privateKeyPath) && !File.ReadAllText(path).Contains("PRIVATE KEY", StringComparison.Ordinal))
            throw new CertificateLoadException(
                $"Http:CertificatePath: '{path}' has no private key. Set Http:CertificateKeyPath (PEM) or use a PFX with key.");
        using var pem = string.IsNullOrWhiteSpace(privateKeyPath)
            ? X509Certificate2.CreateFromPemFile(path)
            : X509Certificate2.CreateFromPemFile(path, privateKeyPath);
        if (!pem.HasPrivateKey)
            return X509CertificateLoader.LoadCertificate(pem.RawData);
        // Ein PEM-Schlüssel ist flüchtig, SslStream braucht auf manchen Plattformen einen gespeicherten (Windows, macOS).
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>Hash über den Inhalt beider Dateien. Folgt Symlinks (Kubernetes-Secrets).</summary>
    private string Stamp()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(File.ReadAllBytes(_certificatePath!));
        if (_keyPath is not null)
            hash.AppendData(File.ReadAllBytes(_keyPath));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private void StartWatching()
    {
        var folders = new[] { _certificatePath, _keyPath }
            .Where(p => p is not null)
            .Select(p => Path.GetDirectoryName(p!)!)
            .Distinct(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false,
                };
                watcher.Changed += OnFileEvent;
                watcher.Created += OnFileEvent;
                watcher.Renamed += OnFileEvent;
                watcher.Deleted += OnFileEvent;
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception e) when (e is IOException or ArgumentException or PlatformNotSupportedException)
            {
                // Kein Watcher: der Timer certificate-check lädt trotzdem neu, nur später.
                LogWatcherFailed(_logger, e, folder);
            }
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        lock (_sync)
        {
            _debounce ??= _time.CreateTimer(_ => ReloadIfChanged(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
        _debounce?.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "TLS certificate loaded: {Subject} ({Thumbprint}), valid until {NotAfter:u}")]
    private static partial void LogLoaded(ILogger logger, string subject, string thumbprint, DateTimeOffset notAfter);

    [LoggerMessage(Level = LogLevel.Information, Message = "TLS certificate reloaded: {Subject} ({Thumbprint}), valid until {NotAfter:u}")]
    private static partial void LogReloaded(ILogger logger, string subject, string thumbprint, DateTimeOffset notAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "TLS certificate changed but cannot be loaded, keeping the current one: {Error}")]
    private static partial void LogReloadFailed(ILogger logger, Exception exception, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot watch {Folder} for certificate changes, the hourly check reloads instead")]
    private static partial void LogWatcherFailed(ILogger logger, Exception exception, string folder);
}
