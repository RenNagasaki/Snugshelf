using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Appearance;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Avatars;
using Snugshelf.Server.Http;
using Entity = Snugshelf.Core.Entities.Appearance;

namespace Snugshelf.Server.Appearance;

/// <summary>
/// Erscheinungsbild des Servers, wie Web und Apps es laden (D116). <see cref="LogoUrl"/> (D155): the server logo,
/// unsigned and versioned (<c>api/v1/appearance/logo?v=&lt;sha8&gt;</c>, relative to <c>Http:BaseUrl</c>), <c>null</c> = the
/// product mark; <see cref="LogoAspect"/> its width divided by height (1 to 4).
/// </summary>
public sealed record AppearanceView(string Accent, string Mode, string Corners, string Headings, string? ServerName, bool HomeHero,
    DateTimeOffset? UpdatedAt, string? LogoUrl = null, double? LogoAspect = null)
{
    public static AppearanceView From(Entity a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var version = AvatarFileNames.Version(a.LogoFile);
        return new(a.Accent, a.Mode, a.Corners, a.Headings, a.ServerName, a.HomeHero, a.UpdatedAt,
            version is null ? null : string.Create(CultureInfo.InvariantCulture, $"api/v1/appearance/logo?v={version}"),
            version is null ? null : a.LogoAspect);
    }
}

/// <summary>Ersetzt das ganze Erscheinungsbild. Werte aus <see cref="AppearanceValues"/>, <c>serverName</c> leer = Produktname.</summary>
public sealed record AppearanceUpdate(string Accent, string Mode, string Corners, string Headings, string? ServerName, bool HomeHero);

public sealed class AppearanceService(IDbContextFactory<SnugshelfDbContext> contexts, IAvatarStore avatars, TimeProvider time)
{
    public async Task<AppearanceView> GetAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.Appearance.AsNoTracking().SingleAsync(a => a.Id == Entity.SingletonId, cancellationToken).ConfigureAwait(false);
        return AppearanceView.From(row);
    }

    /// <summary>Unbekannter Wert oder zu langer Name → Ablehnung (400 <c>request.invalid</c>), sonst gespeichert. Gleichzeitiges Ersetzen: der letzte gewinnt.</summary>
    public async Task<(AppearanceView? View, SettingsError? Error)> ReplaceAsync(AppearanceUpdate update, CancellationToken cancellationToken)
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

    /// <summary>
    /// <c>PUT /appearance/logo</c> (D155): processes the upload (aspect 1:1 to 4:1, height 128), stores it in the row and
    /// deletes the replaced file after the commit. An error code of <see cref="AvatarErrors"/> leaves everything as it was.
    /// </summary>
    public async Task<(AppearanceView? View, string? Error)> SetLogoAsync(Stream content, AvatarCrop? crop, CancellationToken cancellationToken)
    {
        var saved = await avatars.SaveAsync(new AvatarTarget(AvatarTargetKind.Logo), content, crop, cancellationToken).ConfigureAwait(false);
        if (saved.FileName is not { } file)
            return (null, saved.ErrorCode);
        return (await ReplaceLogoAsync(file, saved.Aspect, cancellationToken).ConfigureAwait(false), null);
    }

    /// <summary><c>DELETE /appearance/logo</c>: back to the product mark, the file goes after the commit.</summary>
    public Task<AppearanceView> DeleteLogoAsync(CancellationToken cancellationToken) => ReplaceLogoAsync(null, null, cancellationToken);

    /// <summary>The current logo file when <paramref name="version"/> is its version, otherwise <c>null</c>.</summary>
    public async Task<AvatarFile?> OpenLogoAsync(string? version, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(version))
            return null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var file = await db.Appearance.AsNoTracking().Where(a => a.Id == Entity.SingletonId).Select(a => a.LogoFile)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (AvatarFileNames.Version(file) != version || avatars.Resolve(file) is not { } path)
            return null;
        return new AvatarFile(path, AvatarFileNames.ContentType(file!)!);
    }

    private async Task<AppearanceView> ReplaceLogoAsync(string? file, double? aspect, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await db.Appearance.SingleAsync(a => a.Id == Entity.SingletonId, cancellationToken).ConfigureAwait(false);
            var old = row.LogoFile;
            row.LogoFile = file;
            row.LogoAspect = aspect;
            row.UpdatedAt = time.GetUtcNow();
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                continue;
            }
            if (old is not null && old != file)
                avatars.Delete(old);
            return AppearanceView.From(row);
        }
    }

    private static SettingsError? Validate(AppearanceUpdate update)
    {
        if (!AppearanceValues.Accents.Contains(update.Accent))
            return Refused($"Unknown accent '{update.Accent}'.", ProblemText.Of("problems.request.invalid.appearance_accent", ("value", update.Accent)));
        if (!AppearanceValues.Modes.Contains(update.Mode))
            return Refused($"Unknown mode '{update.Mode}'.", ProblemText.Of("problems.request.invalid.appearance_mode", ("value", update.Mode)));
        if (!AppearanceValues.Corners.Contains(update.Corners))
            return Refused($"Unknown corners '{update.Corners}'.", ProblemText.Of("problems.request.invalid.appearance_corners", ("value", update.Corners)));
        if (!AppearanceValues.Headings.Contains(update.Headings))
            return Refused($"Unknown headings '{update.Headings}'.", ProblemText.Of("problems.request.invalid.appearance_headings", ("value", update.Headings)));
        if (update.ServerName is { } name && name.Trim().Length > AppearanceValues.ServerNameMaxLength)
        {
            return Refused($"serverName is longer than {AppearanceValues.ServerNameMaxLength} characters.",
                ProblemText.Of("problems.request.invalid.appearance_server_name_length", ("max", AppearanceValues.ServerNameMaxLength)));
        }
        return null;
    }

    private static SettingsError Refused(string message, ProblemText text) => new(ProblemCodes.BadRequest, message, text);
}
