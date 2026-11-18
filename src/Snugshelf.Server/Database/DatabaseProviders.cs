using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Data.Postgres;
using Snugshelf.Data.Sqlite;
using Snugshelf.Server.Health;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Database;

/// <summary>
/// Die einzige Stelle, an der der Provider gewählt wird (DATABASE.md, kein <c>if (isSqlite)</c> sonst). Host und CLI
/// nutzen sie beide. Die Einstellungen sind in Schritt 1 geprüft, deshalb hier kein Rückfall auf SQLite.
/// </summary>
public static class DatabaseProviders
{
    public static IDatabaseProvider Create(DatabaseSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!DatabaseKinds.TryParse(settings.Provider, out var kind))
            throw new InvalidOperationException($"Database:Provider '{settings.Provider}' is not supported.");
        return kind switch
        {
            DatabaseKind.Postgres => new PostgresProvider(settings.ConnectionString
                ?? throw new InvalidOperationException("Database:ConnectionString is required for postgres.")),
            DatabaseKind.Sqlite => new SqliteProvider(settings.SqlitePath),
            _ => throw new InvalidOperationException($"Unknown provider {kind}."),
        };
    }

    /// <summary>DB-Dienste des Hosts. Alles faul über die Einstellungen, die erst nach dem Aufbau feststehen.</summary>
    public static IServiceCollection AddSnugshelfDatabase(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => Create(sp.GetRequiredService<SnugshelfSettings>().Database));
        services.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp =>
            new SnugshelfDbContextFactory(sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<DatabaseMigrator>();
        services.AddSingleton(sp => sp.GetRequiredService<IDatabaseProvider>().CreateInstanceLock());
        services.AddSingleton<IJobLock, InProcessJobLock>();
        services.AddSingleton(sp => new ProviderLockFile(sp.GetRequiredService<SnugshelfSettings>().Paths.Config));
        services.AddSingleton<InstanceLockHolder>();
        services.AddSingleton<ProcessExitCode>();
        services.AddHostedService<InstanceLockMonitor>();
        services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: [HealthEndpoints.ReadyTag]);
        return services;
    }

    /// <summary>Startschritte 4 bis 8 für den Host: dieselbe Logik wie die CLI, Meldungen ins Log.</summary>
    public static DatabaseStartup CreateStartup(IServiceProvider services, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new DatabaseStartup(
            services.GetRequiredService<IDatabaseProvider>(),
            services.GetRequiredService<IInstanceLock>(),
            services.GetRequiredService<DatabaseMigrator>(),
            services.GetRequiredService<ProviderLockFile>(),
            new LoggerStartupReporter(logger));
    }
}
