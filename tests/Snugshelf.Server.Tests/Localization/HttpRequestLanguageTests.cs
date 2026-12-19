using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Localization;

/// <summary><see cref="IRequestLanguage"/> in the host: stored user language, server language, once per request.</summary>
public sealed class HttpRequestLanguageTests : IDisposable
{
    private readonly SnugshelfFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task The_stored_user_language_beats_the_header_and_is_read_once_per_request()
    {
        var userId = await AddUserAsync("de");
        await using var scope = _factory.Services.CreateAsyncScope();
        Request(scope, userId, "en-US");
        var language = scope.ServiceProvider.GetRequiredService<IRequestLanguage>();

        Assert.Equal("de", await language.GetAsync(TestContext.Current.CancellationToken));
        await SetLocaleAsync(userId, "en");
        Assert.Equal("de", await language.GetAsync(TestContext.Current.CancellationToken));

        await using var next = _factory.Services.CreateAsyncScope();
        Request(next, userId, "de");
        Assert.Equal("en", await next.ServiceProvider.GetRequiredService<IRequestLanguage>().GetAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_a_user_language_and_a_supported_header_the_server_language_applies()
    {
        var userId = await AddUserAsync(null);
        await SetServerLanguageAsync("de-DE");

        Assert.Equal("de", await ResolveAsync(userId, "fr-FR"));
        Assert.Equal("de", await ResolveAsync(null, null));
        Assert.Equal("en", await ResolveAsync(userId, "en-GB,de;q=0.5"));

        await SetServerLanguageAsync("fr-FR");
        Assert.Equal("en", await ResolveAsync(null, "fr-FR"));
    }

    private async Task<string> ResolveAsync(Guid? userId, string? acceptLanguage)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        Request(scope, userId, acceptLanguage);
        return await scope.ServiceProvider.GetRequiredService<IRequestLanguage>().GetAsync(TestContext.Current.CancellationToken);
    }

    private static void Request(AsyncServiceScope scope, Guid? userId, string? acceptLanguage)
    {
        var context = new DefaultHttpContext
        {
            User = userId is { } id
                ? new ClaimsPrincipal(new ClaimsIdentity([new Claim(SnugshelfClaims.Subject, id.ToString())], "test"))
                : new ClaimsPrincipal(new ClaimsIdentity()),
        };
        if (acceptLanguage is not null)
            context.Request.Headers.AcceptLanguage = acceptLanguage;
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
    }

    private async Task<Guid> AddUserAsync(string? locale)
    {
        await using var db = await ContextAsync();
        var user = new User { Name = "alice", NameKey = "ALICE", Locale = locale };
        db.Users.Add(user);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return user.Id;
    }

    private async Task SetLocaleAsync(Guid userId, string locale)
    {
        await using var db = await ContextAsync();
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, locale), TestContext.Current.CancellationToken);
    }

    private async Task SetServerLanguageAsync(string language)
    {
        await using var db = await ContextAsync();
        await db.ServerSettings.ExecuteUpdateAsync(s => s.SetProperty(x => x.MetadataLanguage, language), TestContext.Current.CancellationToken);
    }

    private Task<SnugshelfDbContext> ContextAsync() =>
        _factory.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
}
