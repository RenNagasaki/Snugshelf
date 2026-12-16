using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Snugshelf.Server.Http;

/// <summary>
/// <c>ETag</c> und <c>If-None-Match</c> für Antworten mit signierten Bild-URLs (ARCHITECTURE §7 „Caching“, D17, M2 Welle
/// 0b): Hash über den JSON-Inhalt. Die Bild-URLs im Inhalt tragen Fenster N, <c>kid</c> und eine MAC über die
/// <c>TokenGeneration</c>, das <c>ETag</c> ändert sich also bei jedem Fensterwechsel, Passwortwechsel und <c>keys/rotate</c>,
/// eine Revalidierung bekommt dann 200 mit frischen URLs statt 304 mit ungültigen. Eine Stelle für alle diese Antworten.
/// </summary>
public static class ImageEtag
{
    /// <summary>200 mit <c>ETag</c>, oder 304, wenn der Client denselben Stand hat.</summary>
    public static Results<Ok<T>, StatusCodeHttpResult> OkOrNotModified<T>(HttpContext context, T value) =>
        NotModified(context, value) ? TypedResults.StatusCode(StatusCodes.Status304NotModified) : TypedResults.Ok(value);

    /// <summary><see cref="OkOrNotModified{T}"/> for handlers that can also answer with a problem.</summary>
    public static Results<Ok<T>, StatusCodeHttpResult, ProblemHttpResult> Cached<T>(HttpContext context, T value) =>
        NotModified(context, value) ? TypedResults.StatusCode(StatusCodes.Status304NotModified) : TypedResults.Ok(value);

    /// <summary>Sets <c>ETag</c> and <c>Cache-Control</c>; true when <c>If-None-Match</c> names the same state.</summary>
    private static bool NotModified<T>(HttpContext context, T value)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var tag = Compute(JsonSerializer.SerializeToUtf8Bytes(value, options));
        context.Response.Headers.ETag = tag;
        context.Response.Headers.CacheControl = "private, no-cache";
        return Matches(context, tag);
    }

    /// <summary>
    /// 200 with the already serialized JSON <paramref name="body"/>, or 304. The <c>ETag</c> covers the body and
    /// <paramref name="extra"/> (view documents and enriched raw answers: language and catalogue hash), so an equal body
    /// for another language or catalogue never revalidates. The image window stays covered through the signed URLs in the body.
    /// </summary>
    public static IResult OkOrNotModified(HttpContext context, ReadOnlyMemory<byte> body, string extra)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extra);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(body.Span);
        hash.AppendData([0]);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(extra));
        var tag = "\"" + Convert.ToHexStringLower(hash.GetHashAndReset())[..32] + "\"";
        context.Response.Headers.ETag = tag;
        context.Response.Headers.CacheControl = "private, no-cache";
        return Matches(context, tag) ? TypedResults.StatusCode(StatusCodes.Status304NotModified) : Json(body);
    }

    /// <summary>Writes already serialized JSON with the status the response already has (200 unless a result set another).</summary>
    public static IResult Json(ReadOnlyMemory<byte> body) => new JsonBodyResult(body);

    private static bool Matches(HttpContext context, string tag) =>
        EntityTagHeaderValue.TryParseList([.. context.Request.Headers.IfNoneMatch.OfType<string>()], out var sent)
        && sent.Any(t => t.Tag.Equals(tag, StringComparison.Ordinal) || t.Tag.Equals("*", StringComparison.Ordinal));

    private sealed class JsonBodyResult(ReadOnlyMemory<byte> body) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.ContentType = "application/json; charset=utf-8";
            httpContext.Response.ContentLength = body.Length;
            await httpContext.Response.Body.WriteAsync(body, httpContext.RequestAborted).ConfigureAwait(false);
        }
    }

    /// <summary>Starkes <c>ETag</c> aus 128 Bit SHA-256 des Inhalts.</summary>
    public static string Compute(ReadOnlySpan<byte> content) => "\"" + Convert.ToHexStringLower(SHA256.HashData(content))[..32] + "\"";
}
