using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Snugshelf.Data;

/// <summary>
/// Erzeugt Kontexte für den gewählten Provider. Host, CLI und Tests nutzen dieselbe Fabrik, damit es genau eine
/// Stelle gibt, an der Optionen entstehen. <paramref name="configure"/> ergänzt z. B. Interceptoren der Tests.
/// <paramref name="time"/> is the clock of the save stamps (D157 (1)); the host passes its <see cref="TimeProvider"/>.
/// </summary>
public sealed class SnugshelfDbContextFactory : IDbContextFactory<SnugshelfDbContext>
{
    private readonly IDatabaseProvider _provider;
    private readonly DbContextOptions<SnugshelfDbContext> _options;
    private readonly TimeProvider _time;

    public SnugshelfDbContextFactory(IDatabaseProvider provider, ILoggerFactory? loggerFactory = null, Action<DbContextOptionsBuilder>? configure = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
        _time = time ?? TimeProvider.System;
        var builder = new DbContextOptionsBuilder<SnugshelfDbContext>();
        provider.ConfigureDbContext(builder);
        if (loggerFactory is not null)
            builder.UseLoggerFactory(loggerFactory);
        configure?.Invoke(builder);
        _options = builder.Options;
    }

    public SnugshelfDbContext CreateDbContext() => new(_options, _provider, _time);
}
