using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data;

/// <summary>
/// Gemeinsames Modell beider Provider (DATABASE.md). Modell-Regeln: GUIDv7-Schlüssel (<see cref="Entity"/>),
/// <see cref="DateTimeOffset"/> nur in UTC, <see cref="IVersioned.Version"/> als Concurrency Token, das beim Speichern
/// steigt. Keine Datenbank-Enums, keine Array-Spalten. Danach passt der Provider das Modell an.
/// </summary>
public sealed class SnugshelfDbContext(DbContextOptions<SnugshelfDbContext> options, IDatabaseProvider provider) : DbContext(options)
{
    public DbSet<DatabaseInfo> DatabaseInfo => Set<DatabaseInfo>();

    public DbSet<AdminNotice> AdminNotices => Set<AdminNotice>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
        provider.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SnugshelfDbContext).Assembly);

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(Entity).IsAssignableFrom(entity.ClrType))
                modelBuilder.Entity(entity.ClrType).Property(nameof(Entity.Id)).ValueGeneratedNever();
            if (typeof(IVersioned).IsAssignableFrom(entity.ClrType))
                modelBuilder.Entity(entity.ClrType).Property(nameof(IVersioned.Version)).IsConcurrencyToken();
        }

        provider.CustomizeModel(modelBuilder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        BumpVersions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        BumpVersions();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void BumpVersions()
    {
        foreach (var entry in ChangeTracker.Entries<IVersioned>())
        {
            if (entry.State == EntityState.Modified)
                entry.Entity.Version++;
        }
    }
}

/// <summary>Speichert jeden Zeitpunkt in UTC (Npgsql verlangt für <c>timestamptz</c> ohnehin Offset 0).</summary>
public sealed class UtcDateTimeOffsetConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(v => v.ToUniversalTime(), v => v.ToUniversalTime());
