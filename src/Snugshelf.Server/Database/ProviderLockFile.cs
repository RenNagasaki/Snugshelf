using Snugshelf.Core.Data;

namespace Snugshelf.Server.Database;

/// <summary>
/// <c>/config/database.lock</c> (DATABASE.md „Provider-Wechsel“): hält den Provider fest, für den <c>/config</c> eingerichtet
/// wurde. Nicht zu verwechseln mit dem Start-Lock (<see cref="IInstanceLock"/>). Eine Zeile Text, atomar geschrieben.
/// </summary>
public sealed class ProviderLockFile(string configDirectory)
{
    public const string FileName = "database.lock";

    public string Path { get; } = System.IO.Path.Combine(configDirectory, FileName);

    /// <summary><c>null</c>, wenn die Datei fehlt. Sonst der Inhalt (getrimmt), auch wenn er kein Provider ist.</summary>
    public string? Read() => File.Exists(Path) ? File.ReadAllText(Path).Trim() : null;

    public void Write(DatabaseKind kind)
    {
        var temp = Path + ".tmp";
        File.WriteAllText(temp, kind.Name() + "\n");
        File.Move(temp, Path, overwrite: true);
    }
}
