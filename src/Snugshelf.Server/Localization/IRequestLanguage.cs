using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Metadata;
using Snugshelf.Server.Auth;
using HeaderLanguage = Snugshelf.Server.Addons.Http.RequestLanguage;

namespace Snugshelf.Server.Localization;

/// <summary>
/// The language of the current request (VIEWS.md 9.1): the signed-in user's <c>User.Locale</c> (D162), else the first
/// supported language of <c>Accept-Language</c>, else the server default that <c>GET /users/me</c> reports as
/// <c>effectiveLanguage</c> for a user without a language. A catalogue's <c>capabilities.languages</c> plays no part.
/// </summary>
public interface IRequestLanguage
{
    /// <summary><c>de</c> or <c>en</c>, resolved once per request.</summary>
    ValueTask<string> GetAsync(CancellationToken cancellationToken);
}

/// <summary>The resolution order of <see cref="IRequestLanguage"/> without I/O.</summary>
public static class RequestLanguages
{
    public static string Resolve(string? userLocale, string? acceptLanguage, string serverMetadataLanguage)
    {
        ArgumentNullException.ThrowIfNull(serverMetadataLanguage);
        if (UiLanguages.IsSupported(userLocale))
            return userLocale!;
        var fromHeader = HeaderLanguage.From(acceptLanguage);
        if (fromHeader != HeaderLanguage.Default || Names(acceptLanguage, HeaderLanguage.Default))
            return fromHeader;
        return UiLanguages.Effective(null, serverMetadataLanguage);
    }

    // RequestLanguage.From answers its default both for a match and for no match; this tells the two apart.
    private static bool Names(string? acceptLanguage, string language) =>
        !string.IsNullOrWhiteSpace(acceptLanguage)
        && StringWithQualityHeaderValue.TryParseList(acceptLanguage.Split(','), out var values)
        && values.Any(v => v.Quality is not 0
            && string.Equals(v.Value.ToString().Split('-')[0], language, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Scoped: reads the user's locale and the server language at most once per request.</summary>
internal sealed class HttpRequestLanguage(IHttpContextAccessor accessor, IDbContextFactory<SnugshelfDbContext> contexts) : IRequestLanguage
{
    private string? _language;

    public async ValueTask<string> GetAsync(CancellationToken cancellationToken)
    {
        if (_language is not null)
            return _language;
        var context = accessor.HttpContext ?? throw new InvalidOperationException("The request language needs an HTTP request.");
        var userId = SnugshelfClaims.UserId(context.User);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var locale = userId is { } id
            ? await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.Locale).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        if (UiLanguages.IsSupported(locale))
            return _language = locale!;
        var server = await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false);
        return _language = RequestLanguages.Resolve(locale, context.Request.Headers.AcceptLanguage.ToString(), server);
    }
}
