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
        await BackfillTextKeysAsync(cancellationToken).ConfigureAwait(false);
        await BackfillPersonKeysAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Trägt <see cref="Person.SearchKey"/> für Personen vor der Migration <c>AddCastPhotosAndThemes</c> nach (D124), wie
    /// <see cref="BackfillTextKeysAsync"/>: Faltung im Code, danach ohne Treffer.
    /// </summary>
    public async Task<int> BackfillPersonKeysAsync(CancellationToken cancellationToken)
    {
        var skipped = new HashSet<Guid>();
        var updated = 0;
        while (true)
        {
            await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var skip = skipped.ToList();
            var people = await context.People.Where(p => p.SearchKey == "" && !skip.Contains(p.Id)).OrderBy(p => p.Id)
                .Take(TextKeyBatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (people.Count == 0)
                return updated;
            foreach (var person in people)
            {
                SnugshelfDbContext.ApplySearchKey(person);
                if (person.SearchKey.Length == 0)
                    skipped.Add(person.Id);
            }
            updated += await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Batch-Größe beim Nachtragen von <see cref="Item.SortKey"/> und <see cref="Item.SearchText"/>.</summary>
    public const int TextKeyBatchSize = 1000;

    /// <summary>
    /// Trägt <see cref="Item.SortKey"/> und <see cref="Item.SearchText"/> für Items nach, die vor der Migration
    /// <c>AddPlayHistory</c> entstanden (M2 Welle 0a): Die Faltung läuft im Code (<c>TextKeys</c>), eine Migration kann sie
    /// nicht. Danach ohne Treffer, also billig bei jedem Start. Items, deren Titel leer gefaltet bleiben, merkt er sich.
    /// </summary>
    public async Task<int> BackfillTextKeysAsync(CancellationToken cancellationToken)
    {
        var skipped = new HashSet<Guid>();
        var updated = 0;
        while (true)
        {
            await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var skip = skipped.ToList();
            var items = await context.Items.Where(i => i.SortKey == "" && !skip.Contains(i.Id)).OrderBy(i => i.Id)
                .Take(TextKeyBatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (items.Count == 0)
                return updated;
            foreach (var item in items)
            {
                SnugshelfDbContext.ApplyTextKeys(item);
                if (item.SortKey.Length == 0)
                    skipped.Add(item.Id);
            }
            updated += await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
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
