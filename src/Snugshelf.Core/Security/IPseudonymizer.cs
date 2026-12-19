namespace Snugshelf.Core.Security;

/// <summary>Zweck eines Pseudonyms (D37). Verschiedene Zwecke geben für denselben User verschiedene Pseudonyme.</summary>
public enum PseudonymPurpose
{
    /// <summary>Sicherheits- und Lösch-Audit.</summary>
    Audit,

    /// <summary>Anonymisierte <c>PlayEvent</c>s, nicht mit dem Audit verknüpfbar.</summary>
    PlayEvent,
}

/// <summary>
/// Pseudonym eines gelöschten Users (D37): HMAC über Zweck und alte UserId mit dem Pseudonym-Schlüssel aus
/// <c>/config/keys</c>. Der Schlüssel rotiert nie, auch nicht bei der Sofort-Rotation, damit alte Pseudonyme zueinander passen.
/// </summary>
public interface IPseudonymizer
{
    /// <summary>Stabil für (Zweck, UserId), base64url ohne Auffüllung.</summary>
    string Pseudonymize(PseudonymPurpose purpose, Guid userId);
}
