using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Appearance;
using Snugshelf.Data;
using Entity = Snugshelf.Core.Entities.Appearance;

namespace Snugshelf.Server.Appearance;

/// <summary>Erscheinungsbild des Servers, wie Web und Apps es laden (D116).</summary>
public sealed record AppearanceView(string Accent, string Mode, string Corners, string Headings, string? ServerName, bool HomeHero,
    DateTimeOffset? UpdatedAt)
{
    public static AppearanceView From(Entity a) => new(a.Accent, a.Mode, a.Corners, a.Headings, a.ServerName, a.HomeHero, a.UpdatedAt);
}

/// <summary>Ersetzt das ganze Erscheinungsbild. Werte aus <see cref="AppearanceValues"/>, <c>serverName</c> leer = Produktname.</summary>
public sealed record AppearanceUpdate(string Accent, string Mode, string Corners, string Headings, string? ServerName, bool HomeHero);

public sealed class AppearanceService(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    public async Task<AppearanceView> GetAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.Appearance.AsNoTracking().SingleAsync(a => a.Id == Entity.SingletonId, cancellationToken).ConfigureAwait(false);
        return AppearanceView.From(row);
    }

    /// <summary>Unbekannter Wert oder zu langer Name → Fehlertext, sonst gespeichert. Gleichzeitiges Ersetzen: der letzte gewinnt.</summary>
    public async Task<(AppearanceView? View, string? Error)> ReplaceAsync(AppearanceUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (Validate(update) is { } error)
            return (null, error);
        var name = string.IsNullOrWhiteSpace(update.ServerName) ? null : update.ServerName.Trim();
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await db.Appearance.SingleAsync(a => a.Id == Entity.SingletonId, cancellationToken).ConfigureAwait(false);
            row.Accent = update.Accent;
            row.Mode = update.Mode;
            row.Corners = update.Corners;
            row.Headings = update.Headings;
            row.ServerName = name;
            row.HomeHero = update.HomeHero;
            row.UpdatedAt = time.GetUtcNow();
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return (AppearanceView.From(row), null);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
            }
        }
    }

    private static string? Validate(AppearanceUpdate update)
    {
        if (!AppearanceValues.Accents.Contains(update.Accent))
            return $"Unknown accent '{update.Accent}'.";
        if (!AppearanceValues.Modes.Contains(update.Mode))
            return $"Unknown mode '{update.Mode}'.";
        if (!AppearanceValues.Corners.Contains(update.Corners))
            return $"Unknown corners '{update.Corners}'.";
        if (!AppearanceValues.Headings.Contains(update.Headings))
            return $"Unknown headings '{update.Headings}'.";
        if (update.ServerName is { } name && name.Trim().Length > AppearanceValues.ServerNameMaxLength)
            return $"serverName is longer than {AppearanceValues.ServerNameMaxLength} characters.";
        return null;
    }
}
