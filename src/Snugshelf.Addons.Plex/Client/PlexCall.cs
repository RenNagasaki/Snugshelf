using System.Net;
using System.Text;

namespace Snugshelf.Addons.Plex;

/// <summary>One request to Plex or plex.tv. The token goes only into the header, and never into <see cref="object.ToString"/>.</summary>
internal sealed record PlexCall(
    HttpMethod Method,
    Uri Server,
    string Relative,
    string? Token,
    string Accept = "application/json",
    string? ClientIdentifier = null,
    string? JsonBody = null,
    int? Start = null,
    int? Size = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(Method).Append(' ').Append(Server.Host).Append(PlexClient.PathOf(Relative));
        return true;
    }
}

/// <summary>
/// An answer whose status the caller judges. <see cref="Body"/> is empty outside 2xx; it may carry tokens and stays out of
/// <see cref="object.ToString"/>.
/// </summary>
internal sealed record PlexAnswer(HttpStatusCode Status, string Body)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Status = ").Append((int)Status);
        return true;
    }
}
