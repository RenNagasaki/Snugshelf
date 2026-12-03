using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Core.Security;

/// <summary>Ergebnis der Prüfung eines Medien-Tokens <c>st</c> (D17). Alles außer <see cref="Valid"/> und <see cref="SessionBlocked"/> ist 401.</summary>
public enum MediaTokenStatus
{
    Valid,

    /// <summary>Kaputt, falsch signiert, fremde Ressource, fremder User oder alte <c>TokenGeneration</c>.</summary>
    Invalid,

    /// <summary>Unbekannte oder nicht mehr gültige <c>kid</c> (Rotation, nach <c>keys/rotate</c> sofort).</summary>
    UnknownKey,

    /// <summary>Bild-Token: Fenster N+1 ist vorbei.</summary>
    Expired,

    /// <summary>Session-Token: Die Session gibt es nicht.</summary>
    SessionUnknown,

    /// <summary>Session-Token: Die Session ist beendet (<see cref="SessionTokenResult.EndReason"/>).</summary>
    SessionEnded,

    /// <summary>Session-Token: Die Session ruht über dem Limit (D30), der Request bekommt 429.</summary>
    SessionBlocked,
}

/// <summary>Ergebnis von <see cref="IMediaUrlSigner.VerifySessionAsync"/>. Ids sind leer, wenn das Token nicht lesbar war.</summary>
public sealed record SessionTokenResult(MediaTokenStatus Status, Guid SessionId, Guid UserId, SessionEndReason? EndReason)
{
    internal static SessionTokenResult Rejected(MediaTokenStatus status, Guid sessionId = default) => new(status, sessionId, Guid.Empty, null);
}

/// <summary>
/// Klartext eines Bild-Tokens, noch ungeprüft. Dient zum Nachschlagen der aktuellen <c>TokenGeneration</c> des Users vor
/// <see cref="IMediaUrlSigner.VerifyImage"/> und für <c>Cache-Control: max-age</c> bis <see cref="ExpiresAt"/>.
/// </summary>
public sealed record ImageTokenInfo(Guid UserId, long Window, string Kid, DateTimeOffset ExpiresAt);

/// <summary>
/// Plain text of a viewer token <c>l1</c>, not yet checked: the viewer to resolve before
/// <see cref="IMediaUrlSigner.VerifyViewer"/> and the key id of its MAC.
/// </summary>
public sealed record ViewerTokenInfo(Guid ViewerId, string Kid);

/// <summary>
/// Signierte Medien-URLs (ARCHITECTURE §7, D17), HMAC-SHA256 mit dem Schlüssel <see cref="SigningKeyPurpose.MediaUrl"/>.
/// Signiert wird mit dem aktuellen Schlüssel, geprüft mit der <c>kid</c> aus dem Token. Die Tokens sind URL-sicher
/// (Pfadsegment und Query) und enthalten keinen Punkt-Pfad.
/// <list type="bullet">
/// <item><b>Session-Token</b> <c>s1.{sessionId}.{kid}.{mac}</c> für Streams, Dateien und Untertitel: HMAC über SessionId
/// und UserId, ohne Ablauf und ohne Generation. Gültig, solange <see cref="ISessionLiveness"/> die Session lebend meldet.</item>
/// <item><b>Bild-Token</b> <c>i1.{userId}.{fenster}.{kid}.{mac}</c>: HMAC über UserId, TokenGeneration, Bild-ID und
/// 24-h-Fenster (UTC). Ausgestellt in Fenster N, gültig bis zum Ende von N+1. Die Generation steht nicht im Token, geprüft
/// wird gegen die aktuelle des Users.</item>
/// <item><b>Viewer token</b> <c>l1.{viewerId}.{kid}.{mac}</c> of a live HLS viewer (LIVE_TV "Stream URL forms"): HMAC over
/// the viewer id and the user id, no expiry. Like <c>s1</c> a bearer capability, valid while the viewer's session lives.</item>
/// </list>
/// </summary>
public interface IMediaUrlSigner
{
    string SignSession(Guid sessionId, Guid userId);

    /// <summary>
    /// Prüft ein Session-Token. <paramref name="pathSessionId"/> ist die SessionId aus dem Pfad (<c>/stream/{sessionId}/{st}/{rev}/…</c>),
    /// bei <c>/files</c> und <c>/subtitles</c> leer. Ob Datei oder Spur zur Session gehören, prüft der Aufrufer.
    /// </summary>
    ValueTask<SessionTokenResult> VerifySessionAsync(string? token, Guid? pathSessionId, CancellationToken cancellationToken);

    string SignImage(Guid userId, long tokenGeneration, Guid imageId);

    /// <summary>Liest den Klartext eines Bild-Tokens ohne Prüfung, <c>null</c> bei kaputtem Format.</summary>
    ImageTokenInfo? ReadImageToken(string? token);

    /// <summary>Prüft ein Bild-Token für <paramref name="imageId"/> gegen die aktuelle Generation des Users aus dem Token.</summary>
    MediaTokenStatus VerifyImage(string? token, Guid imageId, long currentTokenGeneration);

    /// <summary>
    /// Bild eines Anbieters, das Snugshelf durchreicht (D120, Poster der Fix-Match-Kandidaten), z. B. <c>tmdb:/abc.jpg</c>.
    /// Gleiches Format und gleiches Fenster wie <see cref="SignImage"/>, eigener Zweck in der Signatur.
    /// </summary>
    string SignProviderImage(Guid userId, long tokenGeneration, string reference);

    MediaTokenStatus VerifyProviderImage(string? token, string reference, long currentTokenGeneration);

    /// <summary>
    /// Teil des <c>ETag</c> jeder Antwort mit Bild-URLs: aktuelles Fenster N, Generation und aktuelle <c>kid</c> (D17).
    /// Eine Revalidierung über die Fenstergrenze, nach einem Passwortwechsel oder nach <c>keys/rotate</c> gibt so 200.
    /// </summary>
    string ImageUrlVersion(long tokenGeneration);

    string SignViewer(Guid viewerId, Guid userId);

    /// <summary>Reads the plain text of a viewer token without checking it, <c>null</c> for a broken format.</summary>
    ViewerTokenInfo? ReadViewerToken(string? token);

    /// <summary>
    /// Checks format, key and MAC of a viewer token for <paramref name="userId"/> (the user of the viewer's session).
    /// Whether the viewer's session lives is the caller's check.
    /// </summary>
    MediaTokenStatus VerifyViewer(string? token, Guid userId);
}

/// <inheritdoc cref="IMediaUrlSigner"/>
public sealed class MediaUrlSigner(ISigningKeys keys, ISessionLiveness sessions, TimeProvider time) : IMediaUrlSigner
{
    /// <summary>Länge eines Bildfensters.</summary>
    public static readonly TimeSpan ImageWindow = TimeSpan.FromHours(24);

    private const string SessionPrefix = "s1";
    private const string ImagePrefix = "i1";
    private const string ViewerPrefix = "l1";
    private const char Separator = '.';
    private const int MacBytes = 32;

    /// <summary>Längere Werte werden gar nicht erst zerlegt.</summary>
    private const int MaxTokenLength = 160;

    public string SignSession(Guid sessionId, Guid userId)
    {
        var key = keys.Current(SigningKeyPurpose.MediaUrl);
        var mac = SessionMac(key, sessionId, userId);
        return string.Join(Separator, SessionPrefix, sessionId.ToString("N"), key.Kid, Base64Url.EncodeToString(mac));
    }

    public async ValueTask<SessionTokenResult> VerifySessionAsync(string? token, Guid? pathSessionId, CancellationToken cancellationToken)
    {
        if (!TrySplit(token, SessionPrefix, 4, out var parts) || !Guid.TryParseExact(parts[1], "N", out var sessionId)
            || !TryReadMac(parts[3], out var mac))
            return SessionTokenResult.Rejected(MediaTokenStatus.Invalid);
        if (pathSessionId is { } expected && expected != sessionId)
            return SessionTokenResult.Rejected(MediaTokenStatus.Invalid);
        if (keys.Find(SigningKeyPurpose.MediaUrl, parts[2]) is not { } key)
            return SessionTokenResult.Rejected(MediaTokenStatus.UnknownKey, sessionId);

        // Der User steht nicht im Token, er kommt aus der Session. Die Prüfung zählt keine Aktivität (ISessionLiveness).
        var liveness = await sessions.CheckAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (liveness.State == SessionLivenessState.Unknown)
            return SessionTokenResult.Rejected(MediaTokenStatus.SessionUnknown, sessionId);
        if (!CryptographicOperations.FixedTimeEquals(mac, SessionMac(key, sessionId, liveness.UserId)))
            return SessionTokenResult.Rejected(MediaTokenStatus.Invalid, sessionId);

        var status = liveness.State switch
        {
            SessionLivenessState.Alive => MediaTokenStatus.Valid,
            SessionLivenessState.Blocked => MediaTokenStatus.SessionBlocked,
            _ => MediaTokenStatus.SessionEnded,
        };
        return new SessionTokenResult(status, sessionId, liveness.UserId, liveness.EndReason);
    }

    public string SignImage(Guid userId, long tokenGeneration, Guid imageId) =>
        SignWindowed(userId, tokenGeneration, ItemImagePurpose, $"{imageId:N}");

    public string SignProviderImage(Guid userId, long tokenGeneration, string reference) =>
        SignWindowed(userId, tokenGeneration, ProviderImagePurpose, Reference(reference));

    public MediaTokenStatus VerifyImage(string? token, Guid imageId, long currentTokenGeneration) =>
        VerifyWindowed(token, ItemImagePurpose, $"{imageId:N}", currentTokenGeneration);

    public MediaTokenStatus VerifyProviderImage(string? token, string reference, long currentTokenGeneration) =>
        VerifyWindowed(token, ProviderImagePurpose, Reference(reference), currentTokenGeneration);

    private const string ItemImagePurpose = "image/v1";
    private const string ProviderImagePurpose = "provider-image/v1";

    private static string Reference(string reference)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        return reference;
    }

    private string SignWindowed(Guid userId, long tokenGeneration, string kind, string subject)
    {
        var key = keys.Current(SigningKeyPurpose.MediaUrl);
        var window = CurrentWindow();
        var mac = WindowedMac(key, kind, userId, tokenGeneration, subject, window);
        return string.Join(
            Separator,
            ImagePrefix,
            userId.ToString("N"),
            window.ToString(CultureInfo.InvariantCulture),
            key.Kid,
            Base64Url.EncodeToString(mac));
    }

    public ImageTokenInfo? ReadImageToken(string? token) => TryReadImage(token, out var info, out _) ? info : null;

    private MediaTokenStatus VerifyWindowed(string? token, string kind, string subject, long currentTokenGeneration)
    {
        if (!TryReadImage(token, out var info, out var mac))
            return MediaTokenStatus.Invalid;
        if (keys.Find(SigningKeyPurpose.MediaUrl, info.Kid) is not { } key)
            return MediaTokenStatus.UnknownKey;
        if (!CryptographicOperations.FixedTimeEquals(mac, WindowedMac(key, kind, info.UserId, currentTokenGeneration, subject, info.Window)))
            return MediaTokenStatus.Invalid;

        // Gültig in den Fenstern N und N+1. Ein Fenster aus der Zukunft gibt es nur nach einem Uhrsprung zurück, eins wird geduldet.
        var age = CurrentWindow() - info.Window;
        return age switch
        {
            0 or 1 or -1 => MediaTokenStatus.Valid,
            > 1 => MediaTokenStatus.Expired,
            _ => MediaTokenStatus.Invalid,
        };
    }

    public string ImageUrlVersion(long tokenGeneration) => string.Join(
        Separator,
        CurrentWindow().ToString(CultureInfo.InvariantCulture),
        tokenGeneration.ToString(CultureInfo.InvariantCulture),
        keys.Current(SigningKeyPurpose.MediaUrl).Kid);

    public string SignViewer(Guid viewerId, Guid userId)
    {
        var key = keys.Current(SigningKeyPurpose.MediaUrl);
        var mac = ViewerMac(key, viewerId, userId);
        return string.Join(Separator, ViewerPrefix, viewerId.ToString("N"), key.Kid, Base64Url.EncodeToString(mac));
    }

    public ViewerTokenInfo? ReadViewerToken(string? token) => TryReadViewer(token, out var info, out _) ? info : null;

    public MediaTokenStatus VerifyViewer(string? token, Guid userId)
    {
        if (!TryReadViewer(token, out var info, out var mac))
            return MediaTokenStatus.Invalid;
        if (keys.Find(SigningKeyPurpose.MediaUrl, info.Kid) is not { } key)
            return MediaTokenStatus.UnknownKey;
        return CryptographicOperations.FixedTimeEquals(mac, ViewerMac(key, info.ViewerId, userId))
            ? MediaTokenStatus.Valid
            : MediaTokenStatus.Invalid;
    }

    private static bool TryReadViewer(string? token, out ViewerTokenInfo info, out byte[] mac)
    {
        info = null!;
        mac = [];
        if (!TrySplit(token, ViewerPrefix, 4, out var parts) || !Guid.TryParseExact(parts[1], "N", out var viewerId)
            || !TryReadMac(parts[3], out mac))
            return false;
        info = new ViewerTokenInfo(viewerId, parts[2]);
        return true;
    }

    private long CurrentWindow() => WindowOf(time.GetUtcNow());

    /// <summary>Ganzzahlig in Ticks: Eine Division als <c>double</c> rundet kurz vor der Grenze schon ins nächste Fenster.</summary>
    private static long WindowOf(DateTimeOffset instant)
    {
        var ticks = (instant - DateTimeOffset.UnixEpoch).Ticks;
        return ticks >= 0 ? ticks / ImageWindow.Ticks : ((ticks + 1) / ImageWindow.Ticks) - 1;
    }

    private static DateTimeOffset WindowStart(long window) => DateTimeOffset.UnixEpoch + (ImageWindow * window);

    private static bool TryReadImage(string? token, out ImageTokenInfo info, out byte[] mac)
    {
        info = null!;
        mac = [];
        if (!TrySplit(token, ImagePrefix, 5, out var parts) || !Guid.TryParseExact(parts[1], "N", out var userId)
            || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var window)
            || window > WindowOf(DateTimeOffset.MaxValue) - 2 || !TryReadMac(parts[4], out mac))
            return false;
        info = new ImageTokenInfo(userId, window, parts[3], WindowStart(window + 2));
        return true;
    }

    private static bool TrySplit(string? token, string prefix, int count, out string[] parts)
    {
        parts = [];
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
            return false;
        parts = token.Split(Separator);
        return parts.Length == count && string.Equals(parts[0], prefix, StringComparison.Ordinal)
            && parts.All(p => p.Length > 0);
    }

    private static bool TryReadMac(string value, out byte[] mac)
    {
        mac = [];
        if (!Base64Url.IsValid(value, out var length) || length != MacBytes)
            return false;
        mac = Base64Url.DecodeFromChars(value);
        return true;
    }

    private static byte[] SessionMac(SigningKey key, Guid sessionId, Guid userId) =>
        Mac(key, $"snugshelf/st/session/v1|{sessionId:N}|{userId:N}");

    private static byte[] ViewerMac(SigningKey key, Guid viewerId, Guid userId) =>
        Mac(key, $"snugshelf/st/viewer/v1|{viewerId:N}|{userId:N}");

    /// <summary>Für Bilder ergibt das wörtlich die Daten vor D120 (<c>snugshelf/st/image/v1|user|gen|image|window</c>), alte Tokens bleiben gültig.</summary>
    private static byte[] WindowedMac(SigningKey key, string kind, Guid userId, long generation, string subject, long window) =>
        Mac(key, string.Create(CultureInfo.InvariantCulture, $"snugshelf/st/{kind}|{userId:N}|{generation}|{subject}|{window}"));

    private static byte[] Mac(SigningKey key, string data) => HMACSHA256.HashData(key.Material.Span, Encoding.UTF8.GetBytes(data));
}
