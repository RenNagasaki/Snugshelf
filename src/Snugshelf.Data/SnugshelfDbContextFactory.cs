using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Snugshelf.Data;

/// <summary>
/// Erzeugt Kontexte für den gewählten Provider. Host, CLI und Tests nutzen dieselbe Fabrik, damit es genau eine
/// Stelle gibt, an der Optionen entstehen. <paramref name="configure"/> ergänzt z. B. Interceptoren der Tests.
/// </summary>
public sealed class SnugshelfDbContextFactory : IDbContextFactory<SnugshelfDbContext>
{
    private readonly IDatabaseProvider _provider;
    private readonly DbContextOptions<SnugshelfDbContext> _options;

    public SnugshelfDbContextFactory(IDatabaseProvider provider, ILoggerFactory? loggerFactory = null, Action<DbContextOptionsBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
        var builder = new DbContextOptionsBuilder<SnugshelfDbContext>();
        provider.ConfigureDbContext(builder);
        if (loggerFactory is not null)
            builder.UseLoggerFactory(loggerFactory);
        configure?.Invoke(builder);
        _options = builder.Options;
    }

    public SnugshelfDbContext CreateDbContext() => new(_options, _provider);
}
