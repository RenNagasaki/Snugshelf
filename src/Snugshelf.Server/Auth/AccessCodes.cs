using System.Security.Cryptography;
using System.Text;

namespace Snugshelf.Server.Auth;

/// <summary>
/// Einladungs- und Reset-Codes (ARCHITECTURE §7, D42): 26 Zeichen Crockford-Base32 (ohne I, L, O, U) = 130 Bit Zufall,
/// lesbar in 7 Gruppen (6 × 4 und 2). Beim Einlösen zählen Groß- und Kleinschreibung, Leerzeichen und Bindestriche
/// nicht, O gilt als 0, I und L als 1. Gespeichert wird nur der SHA-256 der Normalform.
/// </summary>
public static class AccessCodes
{
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public const int Length = 26;

    public const int GroupSize = 4;

    /// <summary>Neuer Code in Gruppen, z. B. <c>7K2M-…-QF</c>.</summary>
    public static string Generate() => Generate(Length);

    /// <summary>New code of <paramref name="length"/> characters in groups of four (user code: 8, <c>XXXX-XXXX</c>).</summary>
    public static string Generate(int length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        var grouped = new StringBuilder(length + length / GroupSize);
        for (var i = 0; i < length; i++)
        {
            if (i > 0 && i % GroupSize == 0)
                grouped.Append('-');
            grouped.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        }
        return grouped.ToString();
    }

    /// <summary>Normalform oder <c>null</c>, wenn die Eingabe kein Code sein kann.</summary>
    public static string? Normalize(string? input) => Normalize(input, Length);

    /// <summary>Normal form of a code with <paramref name="length"/> characters or <c>null</c>.</summary>
    public static string? Normalize(string? input, int length)
    {
        if (string.IsNullOrEmpty(input) || input.Length > 200)
            return null;
        var builder = new StringBuilder(length);
        foreach (var c in input)
        {
            if (c is '-' || char.IsWhiteSpace(c))
                continue;
            var upper = char.ToUpperInvariant(c);
            upper = upper switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                _ => upper,
            };
            if (!Alphabet.Contains(upper, StringComparison.Ordinal))
                return null;
            builder.Append(upper);
        }
        return builder.Length == length ? builder.ToString() : null;
    }

    /// <summary>SHA-256 hex der Normalform, so steht der Code in der DB.</summary>
    public static string Hash(string normalized)
    {
        ArgumentNullException.ThrowIfNull(normalized);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(normalized)));
    }

    /// <summary>Hash der Eingabe oder <c>null</c>, wenn sie kein Code sein kann.</summary>
    public static string? HashInput(string? input) => HashInput(input, Length);

    /// <summary>Hash of a code with <paramref name="length"/> characters or <c>null</c>.</summary>
    public static string? HashInput(string? input, int length) => Normalize(input, length) is { } normalized ? Hash(normalized) : null;
}
