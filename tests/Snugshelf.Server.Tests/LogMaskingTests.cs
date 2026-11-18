using Serilog.Events;
using Serilog.Parsing;
using Snugshelf.Server.Logging;

namespace Snugshelf.Server.Tests;

public sealed class LogMaskingTests
{
    [Theory]
    [InlineData("/files/1?st=abc", "/files/1?st=***")]
    [InlineData("/files/1?x=1&st=abc&y=2", "/files/1?x=1&st=***&y=2")]
    [InlineData("?token=abc", "?token=***")]
    [InlineData("?TOKEN=abc", "?TOKEN=***")]
    [InlineData("/a%3Fst%3Dabc", "/a%3Fst%3D***")]
    [InlineData("http://h/api/v1/stream/sid/tok/master.m3u8?st=x", "http://h/api/v1/stream/sid/***/master.m3u8?st=***")]
    [InlineData("/prefix/api/v1/stream/sid/tok/seg_1.m4s", "/prefix/api/v1/stream/sid/***/seg_1.m4s")]
    [InlineData("/api/v1/stream/sid", "/api/v1/stream/sid")]
    [InlineData("?first=1&stx=keep&atoken=keep", "?first=1&stx=keep&atoken=keep")]
    [InlineData("", "")]
    public void Masks_tokens(string input, string expected) => Assert.Equal(expected, LogMasking.Apply(input));

    [Fact]
    public void Enricher_masks_nested_properties()
    {
        var evt = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Information,
            null,
            new MessageTemplateParser().Parse("{Url} {List} {Obj}"),
            [
                new LogEventProperty("Url", new ScalarValue(new Uri("http://h/x?st=SECRET"))),
                new LogEventProperty("List", new SequenceValue([new ScalarValue("?token=SECRET")])),
                new LogEventProperty("Obj", new StructureValue([new LogEventProperty("Path", new ScalarValue("/stream/s/SECRET/m"))])),
            ]);

        new MaskingEnricher().Enrich(evt, null!);

        var rendered = evt.RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.DoesNotContain("SECRET", rendered, StringComparison.Ordinal);
        Assert.Contains("***", rendered, StringComparison.Ordinal);
    }
}
