using System.Globalization;
using Snugshelf.Core.Paths;

namespace Snugshelf.Cleanup.Actions.Trash;

/// <summary>
/// Aufbau des Papierkorbs je Bibliotheksordner (DELETION_RULES §Aktionen, Re-Review R-H4):
/// <c>&lt;Ordner&gt;/.snugshelf-trash/&lt;yyyy-MM-dd&gt;/&lt;CandidateId:N&gt;-&lt;MediaFileId:N&gt;/&lt;Dateiname&gt;</c>. Der Ordner aus
/// stabilen IDs ist eindeutig und nach einem Absturz vor dem Commit wiederzufinden (alle Datumsordner).
/// </summary>
public static class TrashLayout
{
    public const string FolderName = ".snugshelf-trash";

    public static string Root(string libraryFolder) => libraryFolder.TrimEnd('/') + "/" + FolderName;

    public static string Key(Guid candidateId, Guid mediaFileId) => candidateId.ToString("N") + "-" + mediaFileId.ToString("N");

    public static string Day(DateTimeOffset now) => now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Target(string libraryFolder, DateTimeOffset now, string key, string fileName) =>
        Root(libraryFolder) + "/" + Day(now) + "/" + key + "/" + fileName;

    /// <summary>Liegt <paramref name="path"/> (normalisiert) unterhalb des Papierkorbs von <paramref name="libraryFolder"/>?</summary>
    public static bool IsInTrash(string path, string libraryFolder)
    {
        var root = Root(libraryFolder);
        return !string.Equals(path, root, StringComparison.Ordinal) && LocalPaths.IsUnder(path, root);
    }

    /// <summary>Sucht <c>*/&lt;key&gt;/&lt;fileName&gt;</c> in allen Datumsordnern (Retry nach Absturz, auch an einem anderen Tag).</summary>
    public static string? Find(string libraryFolder, string key, string fileName)
    {
        var root = Root(libraryFolder);
        if (!Directory.Exists(root))
            return null;
        foreach (var day in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            var candidate = day + "/" + key + "/" + fileName;
            if (File.Exists(candidate))
                return LocalPaths.NormalizeLocal(candidate);
        }
        return null;
    }
}
