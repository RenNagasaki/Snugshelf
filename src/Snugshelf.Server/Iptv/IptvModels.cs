namespace Snugshelf.Server.Iptv;

/// <summary>A visible Live TV channel as the IPTV export writes it; <see cref="LogoHash"/> null when it has no logo.</summary>
public sealed record IptvChannel(Guid Id, int Number, string Name, string? LogoHash);

/// <summary>
/// One folded guide program as the XMLTV export writes it. The endpoint maps titles and item details (work package
/// m6-iptv, Scope 1); the writer writes what it gets.
/// </summary>
public sealed record IptvProgramme(
    Guid ChannelId,
    long ProgramId,
    string Title,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string? SubTitle,
    string? Description,
    IptvCategory? Category,
    int? Season,
    int? Episode,
    int? Year);

public enum IptvCategory
{
    Movie,
    Series,
}
