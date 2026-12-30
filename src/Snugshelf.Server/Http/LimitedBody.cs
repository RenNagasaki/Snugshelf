namespace Snugshelf.Server.Http;

/// <summary>Reads the body of a webhook, whose sender may leave out <c>Content-Length</c> or lie about it.</summary>
internal static class LimitedBody
{
    /// <summary>The body, or <c>null</c> when it is larger than <paramref name="maxBytes"/>.</summary>
    public static async Task<byte[]?> ReadAsync(HttpRequest request, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ContentLength > maxBytes)
            return null;
        using var limited = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (limited.Length + read > maxBytes)
                return null;
            limited.Write(buffer, 0, read);
        }
        return limited.ToArray();
    }
}
