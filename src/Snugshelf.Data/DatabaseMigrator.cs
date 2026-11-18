using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data;

/// <summary>
/// Schema-Stand und Migration (DATABASE.md „Migrationen“, D50). Nur EF-Mittel, kein Raw SQL.
/// Start (Schritt 8) und CLI (<c>db upgrade</c>, Schema-Prüfung der übrigen DB-Befehle) nutzen dieselbe Logik.
/// </summary>
public sealed class DatabaseMigrator(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider clock)
{
    public async Task<SchemaState> GetStateAsync(CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var known = context.Database.GetMigrations().ToList();
        var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var pending = known.Except(applied, StringComparer.Ordinal).ToList();
        var unknown = applied.Except(known, StringComparer.Ordinal).ToList();
        return new SchemaState(applied, pending, unknown);
    }

    /// <summary>Spielt ausstehende Migrationen ein. Ein dem Image unbekannter Stand (neueres Schema) bricht vorher ab.</summary>
    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Legt die Zeile der Meta-Tabelle an, falls sie fehlt, und liefert den dort festgehaltenen Provider.</summary>
    public async Task<string> EnsureDatabaseInfoAsync(DatabaseKind kind, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var info = await context.DatabaseInfo.AsNoTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (info is not null)
            return info.Provider;

        context.DatabaseInfo.Add(new DatabaseInfo { Provider = kind.Name(), CreatedAt = clock.GetUtcNow() });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return kind.Name();
    }
}

/// <summary>Migrationsstand einer DB gegenüber dem Image.</summary>
public sealed record SchemaState(IReadOnlyList<string> Applied, IReadOnlyList<string> Pending, IReadOnlyList<string> Unknown)
{
    /// <summary>Noch keine Migration eingespielt: neue, leere DB.</summary>
    public bool IsNew => Applied.Count == 0;

    /// <summary>Die DB trägt Migrationen, die dieses Image nicht kennt (neueres Schema, z. B. Rückweg mit altem Image).</summary>
    public bool IsNewerThanImage => Unknown.Count > 0;

    public bool IsCurrent => Pending.Count == 0 && Unknown.Count == 0;
}
