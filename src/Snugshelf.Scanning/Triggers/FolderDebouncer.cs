namespace Snugshelf.Scanning.Triggers;

/// <summary>
/// Entprellt Änderungen je Ordner (ARCHITECTURE §5 „Auslöser“: 30 s, sonst löst ein Staffelpaket 20 Scans aus). Ein Ordner
/// ist fällig, wenn seit seiner letzten Änderung <see cref="Quiet"/> vergangen ist. Fällige Ordner derselben Bibliothek
/// kommen zusammen in einen Teil-Scan.
/// </summary>
public sealed class FolderDebouncer(TimeProvider time, TimeSpan quiet)
{
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly Dictionary<(Guid LibraryId, string Folder), DateTimeOffset> _last = [];

    public TimeSpan Quiet => quiet;

    public void Touch(Guid libraryId, string folder)
    {
        lock (_gate)
            _last[(libraryId, folder)] = time.GetUtcNow();
    }

    /// <summary>Fällige Ordner je Bibliothek, danach vergessen.</summary>
    public IReadOnlyList<(Guid LibraryId, IReadOnlyList<string> Folders)> TakeDue() => Take(time.GetUtcNow() - quiet);

    /// <summary>Alles, unabhängig von der Ruhezeit (Herunterfahren: nichts geht verloren).</summary>
    public IReadOnlyList<(Guid LibraryId, IReadOnlyList<string> Folders)> TakeAll() => Take(DateTimeOffset.MaxValue);

    private List<(Guid LibraryId, IReadOnlyList<string> Folders)> Take(DateTimeOffset dueBefore)
    {
        lock (_gate)
        {
            var due = _last.Where(kv => kv.Value <= dueBefore).Select(kv => kv.Key).ToList();
            foreach (var key in due)
                _last.Remove(key);
            return [.. due.GroupBy(k => k.LibraryId)
                .Select(g => (g.Key, (IReadOnlyList<string>)[.. g.Select(k => k.Folder).Order(StringComparer.Ordinal)]))];
        }
    }
}
