using Microsoft.Extensions.Logging;

namespace Snugshelf.Addons.Abstractions;

/// <summary>What the host tells an addon about itself while it configures and runs.</summary>
public sealed class AddonContext
{
    public AddonContext(string id, string version, string folder, ILoggerFactory loggerFactory, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(version);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        Id = id;
        Version = version;
        Folder = folder;
        LoggerFactory = loggerFactory;
        TimeProvider = timeProvider;
    }

    /// <summary>The addon id of the manifest (reverse-DNS, for example <c>org.example.audiobooks</c>).</summary>
    public string Id { get; }

    /// <summary>The installed version of the manifest.</summary>
    public string Version { get; }

    /// <summary>The folder the addon was loaded from (read-only for the addon; data belongs in the store).</summary>
    public string Folder { get; }

    public ILoggerFactory LoggerFactory { get; }

    /// <summary>The host's clock; addons never read the system clock directly, so tests can move time.</summary>
    public TimeProvider TimeProvider { get; }
}
