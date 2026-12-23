using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Mvc;
using Snugshelf.Core.Problems;

namespace Snugshelf.Server.Http;

/// <summary>The server text and the failing fields of one problem, carried beside its <see cref="ProblemDetails"/> (D173).</summary>
public sealed record ProblemPayload(ProblemText? Text, IReadOnlyList<ProblemField>? Fields);

/// <summary>
/// Carries a <see cref="ProblemPayload"/> from <see cref="ApiProblem"/> to <see cref="LocalizedProblemDetails"/> attached to
/// the <see cref="ProblemDetails"/> instance, outside its <c>Extensions</c>: nothing of it is serialized, so a response the
/// problem details service does not write (an <c>Accept</c> without JSON) never carries an internal entry.
/// </summary>
public static class ProblemPayloads
{
    private static readonly ConditionalWeakTable<ProblemDetails, ProblemPayload> Payloads = new();

    public static void Attach(ProblemDetails problem, ProblemText? text, IReadOnlyList<ProblemField>? fields)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (text is null && fields is null)
            return;
        Payloads.AddOrUpdate(problem, new ProblemPayload(text, fields));
    }

    /// <summary>The payload of <paramref name="problem"/>, removed from the table so a second customization sees none.</summary>
    public static bool TryTake(ProblemDetails problem, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ProblemPayload? payload)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (!Payloads.TryGetValue(problem, out payload))
            return false;
        Payloads.Remove(problem);
        return true;
    }
}

/// <summary>
/// Problems written by middleware (rate limit, shutdown, admin networks, IPTV key, media session) mark the request, so
/// <see cref="LocalizedProblemDetails"/> takes the language from <c>Accept-Language</c> only and never reads the database.
/// </summary>
public static class ProblemLanguage
{
    private static readonly object HeaderOnlyKey = new();

    public static void UseHeaderOnly(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Items[HeaderOnlyKey] = true;
    }

    public static bool IsHeaderOnly(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.ContainsKey(HeaderOnlyKey);
    }
}
