namespace Snugshelf.Server.Startup;

/// <summary>Exit-Codes des Prozesses (an sysexits.h angelehnt), damit Betreiber und Tests Abbrüche unterscheiden.</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    /// <summary>Healthcheck: nicht gesund.</summary>
    public const int Unhealthy = 1;
    /// <summary>CLI: falscher Aufruf oder Unterbefehl noch nicht verfügbar.</summary>
    public const int Usage = 64;
    /// <summary>Schema-Stand passt nicht: ausstehende Migrationen bei <c>AutoMigrate=false</c> oder in der CLI, neueres Schema als das Image (D50).</summary>
    public const int SchemaMismatch = 65;
    /// <summary>CLI <c>addons</c>: invalid manifest, key or folder (EX_DATAERR, the value of <see cref="SchemaMismatch"/>).</summary>
    public const int DataError = 65;
    /// <summary>Eigenes TLS-Zertifikat nicht lesbar oder ohne privaten Schlüssel (Startschritt 14, M0 T9).</summary>
    public const int CertificateUnusable = 66;
    /// <summary>Datenbank nicht erreichbar (Startschritt 4).</summary>
    public const int DatabaseUnavailable = 69;
    /// <summary>Migration gescheitert (Startschritt 8).</summary>
    public const int MigrationFailed = 70;
    /// <summary>Ein Ordner aus Startschritt 2 ist nicht schreibbar.</summary>
    public const int CannotCreate = 73;
    /// <summary>Schlüssel in <c>/config/keys</c> unlesbar oder nicht schreibbar (M0 T8).</summary>
    public const int KeysUnusable = 74;
    /// <summary>Start-Lock von einer anderen Instanz belegt oder im Betrieb verloren (D26).</summary>
    public const int InstanceLocked = 75;
    /// <summary>Ungültige Konfiguration (Schritt 1) oder unpassende Datenbank (Schritte 4, 6, 8: Version, Pooler, Provider, <c>pg_trgm</c>).</summary>
    public const int Config = 78;
    /// <summary>The built-in library types register an item kind with different descriptors or a type twice (D168).</summary>
    public const int LibraryTypesInvalid = 79;
}
