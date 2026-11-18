namespace Snugshelf.Server.Startup;

/// <summary>
/// Startschritt 2 (ARCHITECTURE §9): <c>/config</c>, <c>/cache</c> und <c>/transcode</c> müssen schreibbar sein.
/// Fehlt ein Ordner, wird er angelegt. Sonst nennt die Meldung UID/GID und den nötigen <c>chown</c>.
/// </summary>
public static class FolderAccessCheck
{
    public static IReadOnlyList<string> Check(IEnumerable<(string Setting, string Path)> folders, (uint Uid, uint Gid)? identity)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var errors = new List<string>();
        foreach (var (setting, path) in folders)
        {
            var problem = Probe(path);
            if (problem is not null)
                errors.Add(Describe(setting, path, problem, identity));
        }
        return errors;
    }

    private static string? Probe(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, $".snugshelf-write-test-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    private static string Describe(string setting, string path, string problem, (uint Uid, uint Gid)? identity)
    {
        var who = identity is { } id ? $"UID {id.Uid}, GID {id.Gid}" : "the server process";
        var chown = identity is { } i
            ? $"On the host, give the mounted folder to that user, e.g. 'chown -R {i.Uid}:{i.Gid} <host folder of {path}>', "
              + "or run the container with a different user (compose 'user:', Kubernetes 'securityContext.runAsUser')."
            : "Grant the server process write access to it.";
        return $"{setting}: '{path}' is not writable for {who} ({problem}). {chown}";
    }
}
