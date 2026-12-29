using System.Text.Json.Nodes;

namespace Snugshelf.Core.Security;

/// <summary>
/// Kind of a security audit entry (DATA_MODEL <c>SecurityAudit.Kind</c>, D51), stored as its text: a core kind
/// by its name, an addon kind as <c>&lt;addonId&gt;:&lt;name&gt;</c> (ADDONS.md 3). <see cref="From"/> validates;
/// <c>default</c> carries no text and is refused wherever it is stored or printed.
/// </summary>
public readonly partial record struct SecurityAuditKind
{
    public const int MaxLength = 200;

    private const int MaxAddonIdLength = 100;

    private readonly string? _value;

    private SecurityAuditKind(string value) => _value = value;

    /// <summary>The stored text.</summary>
    public string Value => _value ?? throw new InvalidOperationException("A default SecurityAuditKind has no value.");

    public override string ToString() => Value;

    public static SecurityAuditKind Login { get; } = new(nameof(Login));

    public static SecurityAuditKind LoginFailed { get; } = new(nameof(LoginFailed));

    public static SecurityAuditKind RefreshReuse { get; } = new(nameof(RefreshReuse));

    public static SecurityAuditKind ResetCodeCreated { get; } = new(nameof(ResetCodeCreated));

    public static SecurityAuditKind ResetViaCli { get; } = new(nameof(ResetViaCli));

    public static SecurityAuditKind ResetRedeemed { get; } = new(nameof(ResetRedeemed));

    public static SecurityAuditKind KeysRotated { get; } = new(nameof(KeysRotated));

    public static SecurityAuditKind RoleChanged { get; } = new(nameof(RoleChanged));

    public static SecurityAuditKind UserDisabled { get; } = new(nameof(UserDisabled));

    public static SecurityAuditKind UserEnabled { get; } = new(nameof(UserEnabled));

    public static SecurityAuditKind UserDeleted { get; } = new(nameof(UserDeleted));

    public static SecurityAuditKind PasswordChanged { get; } = new(nameof(PasswordChanged));

    public static SecurityAuditKind LogoutAll { get; } = new(nameof(LogoutAll));

    public static SecurityAuditKind InviteCreated { get; } = new(nameof(InviteCreated));

    public static SecurityAuditKind InviteRedeemed { get; } = new(nameof(InviteRedeemed));

    public static SecurityAuditKind ApiKeyCreated { get; } = new(nameof(ApiKeyCreated));

    public static SecurityAuditKind ApiKeyDeleted { get; } = new(nameof(ApiKeyDeleted));

    public static SecurityAuditKind DeviceRevoked { get; } = new(nameof(DeviceRevoked));

    public static SecurityAuditKind DeviceCodeApproved { get; } = new(nameof(DeviceCodeApproved));

    public static SecurityAuditKind SetupCompleted { get; } = new(nameof(SetupCompleted));

    public static SecurityAuditKind DatabaseRestored { get; } = new(nameof(DatabaseRestored));

    public static SecurityAuditKind ItemPurged { get; } = new(nameof(ItemPurged));

    public static SecurityAuditKind LibraryDeleted { get; } = new(nameof(LibraryDeleted));

    public static SecurityAuditKind LibraryDeleteCancelled { get; } = new(nameof(LibraryDeleteCancelled));

    /// <summary>Bibliotheken eines Users ersetzt (<c>PUT /users/{id}/libraries</c>), <c>Detail.added</c>/<c>removed</c> mit IDs.</summary>
    public static SecurityAuditKind LibraryAccessChanged { get; } = new(nameof(LibraryAccessChanged));

    /// <summary><c>MaxAge</c> oder <c>UnratedPolicy</c> eines Users geändert, <c>Detail</c> mit altem und neuem Wert (Plan <c>m1-age</c>).</summary>
    public static SecurityAuditKind UserRestrictionsChanged { get; } = new(nameof(UserRestrictionsChanged));

    /// <summary>Webhook-Secret einer *arr-Instanz ausgegeben (Anlegen oder Neusetzen), <c>Detail.renewed</c> unterscheidet.</summary>
    public static SecurityAuditKind ArrWebhookSecretIssued { get; } = new(nameof(ArrWebhookSecretIssued));

    /// <summary>Webhook secret of an addon's service issued (<c>IAddonServices</c>), <c>Detail.addonId</c> and <c>Detail.serviceId</c>.</summary>
    public static SecurityAuditKind ServiceWebhookSecretIssued { get; } = new(nameof(ServiceWebhookSecretIssued));

    /// <summary>Import-Quelle archiviert (<c>DELETE /import/sources/{id}</c>, D44), <c>Detail</c> mit Quell-Id und Typ.</summary>
    public static SecurityAuditKind ImportSourceArchived { get; } = new(nameof(ImportSourceArchived));

    /// <summary>Archivierte Quelle endgültig bereinigt (<c>?purge=true</c>, Job <c>import-purge</c>, D44), <c>Detail</c> mit Zählern (Review Restplan N-7).</summary>
    public static SecurityAuditKind ImportSourcePurged { get; } = new(nameof(ImportSourcePurged));

    /// <summary>Quelle reaktiviert (D46), <c>Detail.newInstance</c> bei <c>acceptNewInstance</c>.</summary>
    public static SecurityAuditKind ImportSourceReactivated { get; } = new(nameof(ImportSourceReactivated));

    /// <summary><c>HistoryBaselineAt</c> gesetzt (Lauf, <c>confirm-baseline</c> oder <c>POST /libraries/{id}/history-baseline</c>, D19), <c>Detail</c> mit Bibliotheks-Ids und Weg.</summary>
    public static SecurityAuditKind HistoryBaselineSet { get; } = new(nameof(HistoryBaselineSet));

    /// <summary>Ein Admin hat die Daten eines anderen Users exportiert (<c>GET /users/{id}/export</c>, Review Restplan N-7), <c>Detail.scope</c>.</summary>
    public static SecurityAuditKind UserDataExported { get; } = new(nameof(UserDataExported));

    /// <summary>An admin enabled an addon (<c>PUT /addons/{id}/enabled</c>), effective at the next start, <c>Detail.addonId</c>.</summary>
    public static SecurityAuditKind AddonEnabled { get; } = new(nameof(AddonEnabled));

    /// <summary>An admin disabled an addon (<c>PUT /addons/{id}/enabled</c>), effective at the next start, <c>Detail.addonId</c>.</summary>
    public static SecurityAuditKind AddonDisabled { get; } = new(nameof(AddonDisabled));

    /// <summary>An admin asked for a restart (<c>POST /admin/restart</c>).</summary>
    public static SecurityAuditKind ServerRestarted { get; } = new(nameof(ServerRestarted));

    /// <summary>
    /// A user linked a YouTube account for the first time. Written only by images before the addon <c>snugshelf.youtube</c>,
    /// like the two kinds below; the names stay because stored entries are parsed by name.
    /// </summary>
    public static SecurityAuditKind YouTubeAccountLinked { get; } = new(nameof(YouTubeAccountLinked));

    /// <summary>A user linked the YouTube account again (new refresh token), <c>Detail.previousState</c>.</summary>
    public static SecurityAuditKind YouTubeAccountRelinked { get; } = new(nameof(YouTubeAccountRelinked));

    /// <summary>A user removed the YouTube account link (the token is revoked at Google after the commit).</summary>
    public static SecurityAuditKind YouTubeAccountUnlinked { get; } = new(nameof(YouTubeAccountUnlinked));

    /// <summary>An admin installed a new addon or reinstalled a missing or failed one, <c>Detail.addonId</c>, version and trust.</summary>
    public static SecurityAuditKind AddonInstalled { get; } = new(nameof(AddonInstalled));

    /// <summary>An admin staged a newer version of an installed addon, <c>Detail.addonId</c> with old and new version.</summary>
    public static SecurityAuditKind AddonUpdated { get; } = new(nameof(AddonUpdated));

    /// <summary>An admin asked to remove an addon at the next start (<c>DELETE /addons/{id}</c>), <c>Detail.addonId</c>.</summary>
    public static SecurityAuditKind AddonRemoved { get; } = new(nameof(AddonRemoved));

    /// <summary>The data a removed addon left behind was deleted (job <c>addon-delete-data</c>), counts in <c>Detail</c>.</summary>
    public static SecurityAuditKind AddonDataDeleted { get; } = new(nameof(AddonDataDeleted));

    /// <summary>An admin trusted a publisher key, <c>Detail.fingerprint</c>.</summary>
    public static SecurityAuditKind AddonPublisherTrusted { get; } = new(nameof(AddonPublisherTrusted));

    /// <summary>An admin removed the trust of a publisher key, <c>Detail.fingerprint</c>.</summary>
    public static SecurityAuditKind AddonPublisherUntrusted { get; } = new(nameof(AddonPublisherUntrusted));

    /// <summary>An admin added an addon repository, <c>Detail.repositoryId</c> and URL.</summary>
    public static SecurityAuditKind AddonRepositoryAdded { get; } = new(nameof(AddonRepositoryAdded));

    /// <summary>An admin removed an addon repository, <c>Detail.repositoryId</c> and URL.</summary>
    public static SecurityAuditKind AddonRepositoryRemoved { get; } = new(nameof(AddonRepositoryRemoved));

    /// <summary>An admin confirmed an unsigned addon version, <c>Detail.addonId</c>, version and the fingerprint it lost, if any.</summary>
    public static SecurityAuditKind AddonUnsignedConfirmed { get; } = new(nameof(AddonUnsignedConfirmed));

    private static readonly HashSet<string> CoreNames = new(StringComparer.Ordinal)
    {
        nameof(Login),
        nameof(LoginFailed),
        nameof(RefreshReuse),
        nameof(ResetCodeCreated),
        nameof(ResetViaCli),
        nameof(ResetRedeemed),
        nameof(KeysRotated),
        nameof(RoleChanged),
        nameof(UserDisabled),
        nameof(UserEnabled),
        nameof(UserDeleted),
        nameof(PasswordChanged),
        nameof(LogoutAll),
        nameof(InviteCreated),
        nameof(InviteRedeemed),
        nameof(ApiKeyCreated),
        nameof(ApiKeyDeleted),
        nameof(DeviceRevoked),
        nameof(DeviceCodeApproved),
        nameof(SetupCompleted),
        nameof(DatabaseRestored),
        nameof(ItemPurged),
        nameof(LibraryDeleted),
        nameof(LibraryDeleteCancelled),
        nameof(LibraryAccessChanged),
        nameof(UserRestrictionsChanged),
        nameof(ArrWebhookSecretIssued),
        nameof(ServiceWebhookSecretIssued),
        nameof(ImportSourceArchived),
        nameof(ImportSourcePurged),
        nameof(ImportSourceReactivated),
        nameof(HistoryBaselineSet),
        nameof(UserDataExported),
        nameof(AddonEnabled),
        nameof(AddonDisabled),
        nameof(ServerRestarted),
        nameof(YouTubeAccountLinked),
        nameof(YouTubeAccountRelinked),
        nameof(YouTubeAccountUnlinked),
        nameof(AddonInstalled),
        nameof(AddonUpdated),
        nameof(AddonRemoved),
        nameof(AddonDataDeleted),
        nameof(AddonPublisherTrusted),
        nameof(AddonPublisherUntrusted),
        nameof(AddonRepositoryAdded),
        nameof(AddonRepositoryRemoved),
        nameof(AddonUnsignedConfirmed),
    };

    /// <summary>The core kinds, for tests and documentation.</summary>
    public static IReadOnlyCollection<string> CoreKindNames => CoreNames;

    /// <summary>
    /// A core kind by its name or an addon kind <c>&lt;addonId&gt;:&lt;name&gt;</c> (id per ADDONS.md 4.2, at most 100
    /// characters; name <c>^[a-z0-9][a-z0-9-]{0,63}$</c>), at most <see cref="MaxLength"/>. Anything else throws.
    /// </summary>
    public static SecurityAuditKind From(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (CoreNames.Contains(value))
            return new SecurityAuditKind(value);
        var colon = value.IndexOf(':', StringComparison.Ordinal);
        if (value.Length <= MaxLength && colon > 0 && colon <= MaxAddonIdLength
            && AddonIdPattern().IsMatch(value.AsSpan(0, colon)) && LocalNamePattern().IsMatch(value.AsSpan(colon + 1)))
            return new SecurityAuditKind(value);
        throw new ArgumentException($"'{value}' is neither a core security audit kind nor '<addonId>:<name>'.", nameof(value));
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9]+(\\.[a-z0-9-]+)+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex AddonIdPattern();

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex LocalNamePattern();
}

/// <summary>
/// Ein Eintrag im Sicherheits-Audit. <see cref="Detail"/> enthält nie Namen oder Mails (D37).
/// </summary>
public sealed record SecurityAuditEntry(SecurityAuditKind Kind, JsonObject Detail, Guid? UserId = null, Guid? ActorId = null, string? Ip = null);

/// <summary>
/// Schreibt ins Sicherheits-Audit (Tabelle <c>SecurityAudit</c>, D51) in einer eigenen Transaktion. Einträge, die zu
/// einer fachlichen Änderung gehören, schreibt der Aufrufer in deren Transaktion (<c>SecurityAuditService.Add</c>).
/// </summary>
public interface ISecurityAudit
{
    Task WriteAsync(SecurityAuditEntry entry, CancellationToken cancellationToken);
}
