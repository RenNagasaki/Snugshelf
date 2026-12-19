namespace Snugshelf.Core.Entities;

/// <summary>
/// Systemuser (<see cref="User.IsSystem"/>, D37). In M0 nur <c>deleted</c>: Er übernimmt beim Löschen eines Users
/// anonymisierte Historie (ab M3) und Admin-Schutz-Markierungen (ab M4). Er entsteht mit der Migration
/// <c>AddSystemUserDeleted</c>, kann sich nie anmelden, erscheint nie in <c>/users</c> und zählt nie zu „alle User“.
/// </summary>
public static class SystemUsers
{
    /// <summary>Feste ID, damit beide Provider und jede Instanz denselben Systemuser kennen.</summary>
    public static readonly Guid DeletedId = new("00000000-0000-7000-8000-00000000de1e");

    public const string DeletedName = "deleted";

    /// <summary>
    /// <see cref="User.NameKey"/> von <c>deleted</c>. In Kleinbuchstaben, die <see cref="User.NormalizeName"/> nie
    /// erzeugt (sie wandelt in Großbuchstaben): Ein User namens „deleted“ bleibt möglich, der Login findet den Systemuser nie.
    /// </summary>
    public const string DeletedNameKey = "system:deleted";

    public static readonly DateTimeOffset SeededAt = new(2026, 11, 19, 0, 0, 0, TimeSpan.Zero);
}
