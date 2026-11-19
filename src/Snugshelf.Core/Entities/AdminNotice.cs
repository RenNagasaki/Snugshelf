namespace Snugshelf.Core.Entities;

/// <summary>
/// Admin-Hinweis (DATA_MODEL): dedupliziert über (<see cref="Code"/>, <see cref="Scope"/>). Eine Wiederholung erhöht
/// <see cref="Count"/> und <see cref="LastSeenAt"/>, ein bestätigter Hinweis öffnet sich erst bei erneutem Auftreten wieder.
/// </summary>
public sealed class AdminNotice : Entity, IVersioned
{
    public AdminNoticeSeverity Severity { get; set; }

    /// <summary>Stabiler Code wie <c>library.delete_failed</c>, Clients übersetzen darüber.</summary>
    public required string Code { get; set; }

    /// <summary>Worauf sich der Hinweis bezieht (z. B. eine Bibliotheks-ID). Leer heißt: der ganze Server.</summary>
    public string Scope { get; set; } = string.Empty;

    /// <summary>Text der letzten Meldung (englisch, für Admins und das Log).</summary>
    public required string Message { get; set; }

    public int Count { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    public DateTimeOffset? AcknowledgedAt { get; set; }

    /// <summary>
    /// User, der bestätigt hat. Das Löschen des Users setzt ihn auf <c>null</c> (ARCHITECTURE §7, T11). Bewusst ohne FK:
    /// Unter SQLite hätte das Nachrüsten die Tabelle außerhalb einer Transaktion neu gebaut.
    /// </summary>
    public Guid? AcknowledgedBy { get; set; }

    public long Version { get; set; }
}

public enum AdminNoticeSeverity
{
    Info,
    Warning,
    Error,
}
