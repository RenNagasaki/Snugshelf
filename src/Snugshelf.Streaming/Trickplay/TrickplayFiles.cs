using System.Globalization;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.Trickplay;

/// <summary>Einstellungen der Vorschaubilder (D126). Tests setzen sie per DI, sonst gelten die Standardwerte.</summary>
public sealed class TrickplayOptions
{
    /// <summary>Bilder je Version, bei 5 %, 15 %, …, 95 % der Laufzeit.</summary>
    public int Frames { get; set; } = 10;

    public int Width { get; set; } = 480;

    /// <summary><c>-q:v</c> für MJPEG, kleiner ist besser.</summary>
    public int Quality { get; set; } = 5;

    public TimeSpan FrameTimeout { get; set; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// Ablage der Vorschaubilder unter <c>{Paths:Cache}/trickplay/{mediaVersionId}/{n}.jpg</c> (D126), nie in Medienordnern.
/// Erzeugt wird in einen temporären Ordner daneben (<c>{id}.{zufall}.tmp</c>), der erst fertig an seinen Platz wandert.
/// </summary>
public sealed class TrickplayFiles(SnugshelfSettings settings)
{
    public const string TempSuffix = ".tmp";

    public string Root => Path.Combine(settings.Paths.Cache, "trickplay");

    public string DirectoryOf(Guid versionId) => Path.Combine(Root, versionId.ToString("D"));

    public string FrameOf(Guid versionId, int index) =>
        Path.Combine(DirectoryOf(versionId), index.ToString(CultureInfo.InvariantCulture) + ".jpg");

    /// <summary>Erstes und letztes Bild liegen vor (ein geleerter Cache erzeugt neu).</summary>
    public bool Complete(Guid versionId, int count) =>
        count > 0 && File.Exists(FrameOf(versionId, 0)) && File.Exists(FrameOf(versionId, count - 1));

    public string NewTempDirectory(Guid versionId)
    {
        var path = Path.Combine(Root, $"{versionId:D}.{Guid.NewGuid():N}{TempSuffix}");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Ersetzt den Ordner der Version durch <paramref name="temp"/> (mit Bildern) bzw. löscht beide (ohne).</summary>
    public void Commit(Guid versionId, string temp, int count)
    {
        var target = DirectoryOf(versionId);
        TryDelete(target);
        if (count > 0)
            Directory.Move(temp, target);
        else
            TryDelete(temp);
    }

    /// <summary>Löscht einen Ordner samt Inhalt, ohne zu werfen. <c>true</c>, wenn er danach fehlt.</summary>
    public static bool TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Welche Version eines Items die Vorschaubilder trägt und aus welcher Datei sie entstehen (D126).</summary>
public static class TrickplayVersions
{
    /// <summary>Wie die Standardwahl beim Abspielen (<c>DecideFlow</c>): aktive Version mit vorhandener Datei, größte Höhe, dann ID.</summary>
    public static MediaVersion? Best(IEnumerable<MediaVersion> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        return versions.Where(v => v.RemovedAt is null && v.Files.Any(f => f.MissingSince is null))
            .OrderByDescending(v => v.Height ?? 0).ThenBy(v => v.Id).FirstOrDefault();
    }

    /// <summary>Erste vorhandene Datei (bei Teilen der kleinste Teil).</summary>
    public static MediaFile? SourceOf(MediaVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.Files.Where(f => f.MissingSince is null).OrderBy(f => f.PartNumber ?? 0).ThenBy(f => f.Id).FirstOrDefault();
    }

    /// <summary>Laufzeit der Datei, bei einer einteiligen Version ersatzweise die der Version.</summary>
    public static TimeSpan? DurationOf(MediaVersion version, MediaFile file)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(file);
        var duration = file.Runtime ?? (version.Files.Count == 1 ? version.Runtime : null);
        return duration > TimeSpan.Zero ? duration : null;
    }
}
