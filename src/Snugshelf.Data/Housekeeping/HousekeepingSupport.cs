using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.Housekeeping;

/// <summary>
/// Grenzen der <see cref="IHousekeepingStep"/>s. Ein Singleton, Tests ersetzen ihn (kleine Batches, kurze Wartezeit).
/// </summary>
public sealed class HousekeepingOptions
{
    /// <summary>Zeilen je Aufruf eines Schritts, also je Transaktion. Mehr → <see cref="HousekeepingStepResult.More"/>.</summary>
    public int BatchSize { get; init; } = 1000;

    /// <summary>Wie lange ein Schritt auf seine Locks wartet (D66 Punkt 2), danach setzt er in dieser Nacht aus.</summary>
    public TimeSpan LockWait { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Ein Schritt setzt in dieser Nacht aus, weil ein Lock belegt ist (D66 Punkt 2). Der Host verwirft die Transaktion
/// dieses Aufrufs, zählt <c>&lt;name&gt;-skipped</c> im Ergebnis des Jobs und macht mit dem nächsten Schritt weiter. Der
/// Job scheitert daran nicht. Der Vertrag <see cref="IHousekeepingStep"/> bleibt so unverändert.
/// </summary>
public sealed class HousekeepingStepSkippedException : Exception
{
    public HousekeepingStepSkippedException()
    {
    }

    public HousekeepingStepSkippedException(string message)
        : base(message)
    {
    }

    public HousekeepingStepSkippedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Löschen in Batches, sofort in der Transaktion des Aufrufers (nicht über den Change-Tracker, D66 Punkt 11).</summary>
public static class HousekeepingDelete
{
    /// <summary>
    /// Löscht höchstens <paramref name="batchSize"/> Zeilen, auf die <paramref name="condition"/> zutrifft, in einem
    /// Statement (<c>DELETE … WHERE Id IN (SELECT … LIMIT n)</c>): Die Bedingung gilt im selben <c>DELETE</c>.
    /// <see cref="HousekeepingStepResult.More"/>, wenn der Batch voll war.
    /// </summary>
    public static async Task<HousekeepingStepResult> BatchAsync<T>(DbSet<T> set, Expression<Func<T, bool>> condition, int batchSize, CancellationToken cancellationToken)
        where T : Entity
    {
        ArgumentNullException.ThrowIfNull(set);
        var ids = set.Where(condition).OrderBy(x => x.Id).Take(batchSize).Select(x => x.Id);
        var deleted = await set.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return new HousekeepingStepResult(deleted, More: deleted >= batchSize);
    }

    /// <summary>Mehrere Tabellen in einem Aufruf: Zeilen addiert, <see cref="HousekeepingStepResult.More"/>, wenn eine noch mehr hat.</summary>
    public static HousekeepingStepResult Combine(params HousekeepingStepResult[] results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return new HousekeepingStepResult(results.Sum(r => r.Deleted), results.Any(r => r.More));
    }
}
