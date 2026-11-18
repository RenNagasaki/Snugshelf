namespace Snugshelf.Server.Startup;

/// <summary>Exit-Codes des Prozesses (an sysexits.h angelehnt), damit Betreiber und Tests Abbrüche unterscheiden.</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    /// <summary>Healthcheck: nicht gesund.</summary>
    public const int Unhealthy = 1;
    /// <summary>CLI: falscher Aufruf oder Unterbefehl noch nicht verfügbar.</summary>
    public const int Usage = 64;
    /// <summary>Ein Ordner aus Startschritt 2 ist nicht schreibbar.</summary>
    public const int CannotCreate = 73;
    /// <summary>Ungültige Konfiguration (Startschritt 1).</summary>
    public const int Config = 78;
}
