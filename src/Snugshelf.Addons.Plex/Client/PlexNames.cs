namespace Snugshelf.Addons.Plex;

/// <summary>Names the host knows this addon's parts by. <see cref="Source"/> is part of stored rows and never changes.</summary>
internal static class PlexNames
{
    /// <summary>The import source and its capabilities.</summary>
    public const string Source = "plex";

    /// <summary>The named HTTP client of every request, to Plex servers and to plex.tv.</summary>
    public const string HttpClient = "plex";

    public const string RetryDelaySetting = "retry-delay";
}
