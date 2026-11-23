namespace Snugshelf.Data.Lifecycle;

/// <summary>
/// Reichweite eines Widerrufs (D81, B-5): ein User (<see cref="UserId"/>), ein Device (<see cref="DeviceId"/>, mit seinem
/// User) oder alle User (<see cref="AllUsers"/>). <see cref="ExceptDeviceId"/>: dieses Device bleibt angemeldet (eigener
/// Passwortwechsel, ARCHITECTURE §10).
/// </summary>
public sealed record RevocationScope(Guid? UserId, Guid? DeviceId, bool AllUsers, Guid? ExceptDeviceId = null)
{
    public static RevocationScope User(Guid userId, Guid? exceptDeviceId = null) => new(userId, null, false, exceptDeviceId);

    public static RevocationScope Device(Guid userId, Guid deviceId) => new(userId, deviceId, false);

    public static RevocationScope Everyone { get; } = new(null, null, true);
}

/// <summary>
/// Folge einer neuen <c>TokenGeneration</c> oder eines widerrufenen Devices in der DB (D41, D56, D81 B-5): ein Modul
/// beendet hier z. B. die Sessions mit <c>EndReason=Revoked</c> (<c>m3-sessions</c>). Aufgerufen nur von
/// <c>AuthRevocation</c>, im Kontext und in der Transaktion des Aufrufers, vor dessen <c>SaveChanges</c>. Ein Schritt
/// speichert nicht selbst; was er an Sessions ändert, meldet er über <see cref="SnugshelfDbContext.SessionEndings"/>.
/// Auch das CLI (<c>keys rotate --now</c>) ruft die Schritte, deshalb registriert ein Modul sie in Host und CLI.
/// Restore und Löschen eines Users rufen sie nicht (eigene Schritte, M-2, N-3).
/// </summary>
public interface IGenerationRaisedStep
{
    /// <summary>Für Log und Reihenfolge.</summary>
    string Name { get; }

    Task ApplyAsync(SnugshelfDbContext db, RevocationScope scope, CancellationToken cancellationToken);
}
