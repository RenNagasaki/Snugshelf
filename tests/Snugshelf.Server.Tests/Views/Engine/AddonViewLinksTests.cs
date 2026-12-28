using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Server.Views.Routes.Other;

namespace Snugshelf.Server.Tests.Views.Engine;

/// <summary><c>IViewLinks</c> of contract 1.8.0: the WebUI origin of the request, and what counts as the web page of an engine action.</summary>
public sealed class AddonViewLinksTests
{
    private const string Page = "https://example.org/watch?v=1";

    private static AddonViewLinks Links(HttpContext? context = null, string? baseUrl = null)
    {
        var values = new Dictionary<string, string?> { ["Database:ConnectionString"] = "Host=db", ["Http:BaseUrl"] = baseUrl };
        var settings = SettingsLoader.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), string.Empty);
        Assert.True(settings.IsValid, string.Join(Environment.NewLine, settings.Errors));
        return new AddonViewLinks(new WebUiPages(new HttpContextAccessor { HttpContext = context }, settings));
    }

    private static DefaultHttpContext Request(string pathBase)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("media.example.org", 8443);
        context.Request.PathBase = pathBase;
        return context;
    }

    [Theory]
    [InlineData("", null, "https://media.example.org:8443/account?tab=a")]
    [InlineData("/proxy", null, "https://media.example.org:8443/proxy/account?tab=a")]
    [InlineData("", "/snugshelf", "https://media.example.org:8443/snugshelf/account?tab=a")]
    public void A_web_ui_page_gets_the_origin_and_base_path_of_the_request(string pathBase, string? baseUrl, string expected) =>
        Assert.Equal(expected, Links(Request(pathBase), baseUrl).GetWebUiUrl("/account?tab=a"));

    [Fact]
    public void Outside_a_request_the_path_comes_back() => Assert.Equal("/account", Links(baseUrl: "/snugshelf").GetWebUiUrl("/account"));

    [Theory]
    [InlineData("")]
    [InlineData("account")]
    [InlineData("//evil.example")]
    [InlineData("/a//b")]
    [InlineData("/\\evil.example")]
    [InlineData("/a\nb")]
    [InlineData("https://evil.example")]
    public void Anything_but_a_server_path_is_refused(string path) =>
        Assert.Equal("path", Assert.Throws<ArgumentException>(() => Links(Request(string.Empty)).GetWebUiUrl(path)).ParamName);

    [Theory]
    [InlineData("")]
    [InlineData("/account")]
    [InlineData("example.org")]
    [InlineData("http://example.org")]
    [InlineData("ftp://example.org")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https:example.org")]
    [InlineData("https://")]
    [InlineData(" https://example.org")]
    [InlineData("https://example.org/a b")]
    [InlineData("https://example.org\n")]
    public void A_literal_other_than_an_absolute_https_url_is_refused(string url) => AssertRefused(url);

    [Fact]
    public void A_literal_null_or_number_is_refused()
    {
        AssertRefused((string?)null);
        AssertRefused(7);
    }

    private static void AssertRefused(PropValue url) =>
        Assert.Equal("url", Assert.Throws<ArgumentException>(() => Links().WithWebPage(new EngineAction { Engine = "audio-player" }, url)).ParamName);

    [Fact]
    public void The_mark_is_on_an_equal_copy_and_the_given_action_keeps_its_own_marks()
    {
        var action = new EngineAction { Engine = "trailer-embed", Params = ValueMap.Of(("videoKey", "abc")) }.WebUrl("https://example.org/host");

        var marked = Links().WithWebPage(action, Page);
        var bound = Links().WithWebPage(action, PropValue.Bind("view.webUrl"));

        Assert.Equal(action, marked);
        Assert.Equal((null, Page), (ViewAnnotations.Of(marked)!.WebUrl, ViewAnnotations.Of(marked)!.AddonWebPage!.AsString()));
        Assert.Equal("view.webUrl", Assert.IsType<Binding>(ViewAnnotations.Of(bound)!.AddonWebPage).Path.Value);
        Assert.Equal(("https://example.org/host", null), (ViewAnnotations.Of(action)!.WebUrl!.AsString(), ViewAnnotations.Of(action)!.AddonWebPage));
    }
}
