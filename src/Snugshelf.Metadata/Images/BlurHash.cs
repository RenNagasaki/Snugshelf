using System.Text;
using SkiaSharp;

namespace Snugshelf.Metadata.Images;

/// <summary>
/// BlurHash-Kodierung (Algorithmus von Wolt, MIT, https://github.com/woltapp/blurhash, hier nachgebaut statt eines
/// weiteren Pakets). Eingabe ist ein schon verkleinertes Bild, sonst wird es langsam.
/// </summary>
public static class BlurHash
{
    private const string Characters = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz#$%*+,-.:;=?@[]^_{|}~";

    public static string Encode(SKBitmap image, int componentsX = 4, int componentsY = 3)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentOutOfRangeException.ThrowIfLessThan(componentsX, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(componentsX, 9);
        ArgumentOutOfRangeException.ThrowIfLessThan(componentsY, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(componentsY, 9);
        var width = image.Width;
        var height = image.Height;
        var linear = new (double R, double G, double B)[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = image.GetPixel(x, y);
                linear[(y * width) + x] = (ToLinear(pixel.Red), ToLinear(pixel.Green), ToLinear(pixel.Blue));
            }
        }

        var factors = new (double R, double G, double B)[componentsX * componentsY];
        for (var j = 0; j < componentsY; j++)
        {
            for (var i = 0; i < componentsX; i++)
            {
                var normalisation = i == 0 && j == 0 ? 1d : 2d;
                double r = 0, g = 0, b = 0;
                for (var y = 0; y < height; y++)
                {
                    var cosY = Math.Cos(Math.PI * j * y / height);
                    for (var x = 0; x < width; x++)
                    {
                        var basis = normalisation * Math.Cos(Math.PI * i * x / width) * cosY;
                        var pixel = linear[(y * width) + x];
                        r += basis * pixel.R;
                        g += basis * pixel.G;
                        b += basis * pixel.B;
                    }
                }
                var scale = 1d / (width * height);
                factors[(j * componentsX) + i] = (r * scale, g * scale, b * scale);
            }
        }

        var hash = new StringBuilder();
        Append(hash, (componentsX - 1) + ((componentsY - 1) * 9), 1);
        double maximum;
        if (factors.Length > 1)
        {
            var actualMax = factors.Skip(1).Max(f => Math.Max(Math.Abs(f.R), Math.Max(Math.Abs(f.G), Math.Abs(f.B))));
            var quantised = (int)Math.Max(0, Math.Min(82, Math.Floor((actualMax * 166) - 0.5)));
            maximum = (quantised + 1) / 166d;
            Append(hash, quantised, 1);
        }
        else
        {
            maximum = 1;
            Append(hash, 0, 1);
        }

        var dc = factors[0];
        Append(hash, (ToSrgb(dc.R) << 16) + (ToSrgb(dc.G) << 8) + ToSrgb(dc.B), 4);
        foreach (var ac in factors.Skip(1))
        {
            int Quantise(double value) => (int)Math.Max(0, Math.Min(18, Math.Floor((SignPow(value / maximum, 0.5) * 9) + 9.5)));
            Append(hash, (Quantise(ac.R) * 19 * 19) + (Quantise(ac.G) * 19) + Quantise(ac.B), 2);
        }
        return hash.ToString();
    }

    private static void Append(StringBuilder hash, int value, int length)
    {
        for (var i = 1; i <= length; i++)
        {
            var digit = value / (int)Math.Pow(83, length - i) % 83;
            hash.Append(Characters[digit]);
        }
    }

    private static double ToLinear(byte value)
    {
        var v = value / 255d;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static int ToSrgb(double value)
    {
        var v = Math.Clamp(value, 0, 1);
        return v <= 0.0031308 ? (int)((v * 12.92 * 255) + 0.5) : (int)((((1.055 * Math.Pow(v, 1 / 2.4)) - 0.055) * 255) + 0.5);
    }

    private static double SignPow(double value, double exponent) => Math.CopySign(Math.Pow(Math.Abs(value), exponent), value);
}
