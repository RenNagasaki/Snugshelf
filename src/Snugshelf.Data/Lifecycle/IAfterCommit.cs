namespace Snugshelf.Data.Lifecycle;

/// <summary>
/// Seiteneffekt im Speicher, den ein Schritt erst nach dem Commit des Aufrufers freigibt (D63, wie
/// <c>AllUsersChange.Committed()</c>): Caches verwerfen, Sessions im Register schließen, Events veröffentlichen. Bei einem
/// Rollback ruft der Aufrufer <see cref="Committed"/> nicht.
/// </summary>
public interface IAfterCommit
{
    void Committed();
}

/// <summary>Ein <see cref="IAfterCommit"/> aus einer Aktion.</summary>
public sealed class AfterCommit(Action committed) : IAfterCommit
{
    public void Committed() => committed();
}
