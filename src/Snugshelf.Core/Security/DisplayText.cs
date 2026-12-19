using System.Globalization;
using System.Text;

namespace Snugshelf.Core.Security;

/// <summary>
/// Rule for client-chosen names that other people see before a security decision (API key names, the device name of a
/// device code start): no control characters (Cc) and no format characters (Cf, e.g. bidi overrides and isolates),
/// except the zero-width joiner and non-joiner that emoji sequences and Persian or Indic scripts need.
/// </summary>
public static class DisplayText
{
    private const int ZeroWidthNonJoiner = 0x200C;
    private const int ZeroWidthJoiner = 0x200D;

    public static bool HasHiddenCharacters(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value is ZeroWidthNonJoiner or ZeroWidthJoiner)
                continue;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format)
                return true;
        }
        return false;
    }
}
