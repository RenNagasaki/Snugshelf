using Microsoft.Extensions.Configuration;

namespace Snugshelf.Server.Configuration;

/// <summary>
/// Löst <c>Bereich:Name_FILE</c> auf: Der Inhalt der genannten Datei wird zum Wert von <c>Bereich:Name</c>
/// (Docker/Kubernetes-Secrets, ARCHITECTURE §9). Ein abschließender Zeilenumbruch wird entfernt.
/// Beides gleichzeitig gesetzt ist ein Fehler, damit nie unklar ist, welcher Wert gilt.
/// </summary>
public static class FileSecretResolver
{
    public const string FileSuffix = "_FILE";

    public static IConfiguration Resolve(IConfiguration configuration, ICollection<string> errors)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(errors);

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in configuration.AsEnumerable())
        {
            if (value is not null)
                values[key] = value;
        }

        var fileKeys = values.Keys.Where(k => k.EndsWith(FileSuffix, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var fileKey in fileKeys)
        {
            var path = values[fileKey];
            values.Remove(fileKey);
            if (string.IsNullOrWhiteSpace(path))
                continue;

            var target = fileKey[..^FileSuffix.Length];
            if (values.TryGetValue(target, out var direct) && !string.IsNullOrEmpty(direct))
            {
                errors.Add($"{target}: set either {target} or {fileKey}, not both.");
                continue;
            }

            try
            {
                values[target] = File.ReadAllText(path).TrimEnd('\r', '\n');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Nur Pfad und Fehlerart nennen, nie den Inhalt.
                errors.Add($"{fileKey}: cannot read '{path}' ({e.GetType().Name}: {e.Message}).");
            }
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
