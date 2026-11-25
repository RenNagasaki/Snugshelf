namespace Snugshelf.Core.Items;

/// <summary>
/// Auflösungsklassen eines Videos mit ~5 % Spielraum nach unten (beschnittene Filme, Letterbox). Eine Stelle für das Raster
/// (<c>Metadata.Items.ItemResolutions</c>, Filter <c>sd</c>/<c>hd</c>/<c>uhd</c>) und die Lösch-Regeln (<c>resolution</c>,
/// <c>hasNewerVersion</c>).
/// </summary>
public static class VideoResolutions
{
    /// <summary>Ab hier 2160p (2160 Zeilen bzw. 3840 Spalten).</summary>
    public const int UhdHeight = 2000;
    public const int UhdWidth = 3600;

    /// <summary>Ab hier 1080p (1080 Zeilen bzw. 1920 Spalten).</summary>
    public const int FullHdHeight = 1000;
    public const int FullHdWidth = 1800;

    /// <summary>Ab hier 720p (720 Zeilen bzw. 1280 Spalten).</summary>
    public const int HdHeight = 680;
    public const int HdWidth = 1200;

    /// <summary>Ab hier 480p (480 Zeilen bzw. 640 Spalten).</summary>
    public const int SdHeight = 450;
    public const int SdWidth = 600;

    /// <summary>Klasse 4 = 2160p, 3 = 1080p, 2 = 720p, 1 = 480p, 0 = darunter oder unbekannt.</summary>
    public static int Rank(int? height, int? width)
    {
        var h = height ?? 0;
        var w = width ?? 0;
        if (h >= UhdHeight || w >= UhdWidth)
            return 4;
        if (h >= FullHdHeight || w >= FullHdWidth)
            return 3;
        if (h >= HdHeight || w >= HdWidth)
            return 2;
        if (h >= SdHeight || w >= SdWidth)
            return 1;
        return 0;
    }
}
