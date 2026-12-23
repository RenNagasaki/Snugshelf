using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// Field paths in Live TV validation errors (<c>schedule.invalid</c>, <c>request.invalid</c>): the message of a
/// <c>LiveTvResult</c> starts with the camelCase path (<c>blocks[1].entries[0].count</c>) and <c>": "</c>. The endpoints move
/// the path into the problem extension <c>field</c>, so clients never parse the text.
/// </summary>
public static class LiveTvFields
{
    /// <summary>Code of a plain invalid request (same text as <c>ProblemCodes.BadRequest</c> of the host).</summary>
    public const string RequestInvalid = "request.invalid";

    private const string Separator = ": ";

    public static string Message(string field, string text) => field + Separator + text;

    /// <summary>
    /// The form field name of <paramref name="field"/> (VIEWS.md 4.5, a dot path: <c>blocks[1].entries[0].count</c> is
    /// <c>blocks.1.entries.0.count</c>), the key of the problem's <c>errors</c>.
    /// </summary>
    public static string FormPath(string field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Replace("[", ".", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
    }

    /// <summary>A failure whose message starts with <paramref name="field"/> and whose text is also the field's <c>errors</c> entry.</summary>
    public static LiveTvResult<T> Fail<T>(int status, string code, string field, string message, ProblemText text) =>
        LiveTvResult<T>.Fail(status, code, Message(field, message), text, [new ProblemField(FormPath(field), text)]);

    /// <summary>The path and the text of <paramref name="message"/>; no path when it does not start with one.</summary>
    public static (string? Field, string Text) Split(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return (null, "");
        var at = message.IndexOf(Separator, StringComparison.Ordinal);
        if (at <= 0 || message.AsSpan(0, at).ContainsAny(' ', '\t'))
            return (null, message);
        return (message[..at], message[(at + Separator.Length)..]);
    }
}
