using System.Text;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Blanks the comments of C# source and keeps everything else with its line numbers, so a source scan sees identifiers and
/// string literals only. Knows regular, verbatim, raw and interpolated strings with nested holes and character literals.
/// </summary>
internal static class CSharpComments
{
    public static string Blank(string source)
    {
        var scanner = new Scanner(source);
        scanner.Code(0);
        return scanner.Text.ToString();
    }

    private sealed class Scanner(string source)
    {
        private int _at;

        public StringBuilder Text { get; } = new(source.Length);

        /// <summary>Copies code up to the end, or in an interpolation hole up to its <paramref name="closing"/> braces.</summary>
        public void Code(int closing)
        {
            var depth = 0;
            while (_at < source.Length)
            {
                if (closing > 0 && depth == 0 && Run('}') >= closing)
                    return;
                switch (source[_at])
                {
                    case '/' when Next(1) == '/':
                        BlankUntil(source.IndexOf('\n', _at));
                        continue;
                    case '/' when Next(1) == '*':
                        var end = source.IndexOf("*/", _at + 2, StringComparison.Ordinal);
                        BlankUntil(end < 0 ? end : end + 2);
                        continue;
                    case '\'' when CharacterLength() is > 0 and var length:
                        Copy(length);
                        continue;
                    case '"' or '$' or '@' when TryString():
                        continue;
                    case '{':
                        depth++;
                        break;
                    case '}':
                        depth--;
                        break;
                }
                Copy(1);
            }
        }

        private bool TryString()
        {
            var (start, dollars, verbatim) = (_at, 0, false);
            while (start < source.Length && source[start] is '$' or '@')
            {
                if (source[start++] == '$')
                    dollars++;
                else
                    verbatim = true;
            }
            var quotes = 0;
            while (start + quotes < source.Length && source[start + quotes] == '"')
                quotes++;
            if (quotes == 0)
                return false;
            var raw = !verbatim && quotes >= 3;
            Copy(start - _at + (raw ? quotes : 1));
            if (raw)
                Raw(quotes, dollars);
            else
                Quoted(verbatim, dollars > 0);
            return true;
        }

        private void Quoted(bool verbatim, bool interpolated)
        {
            while (_at < source.Length)
            {
                var c = source[_at];
                if ((c == '\\' && !verbatim) || (c == '"' && verbatim && Next(1) == '"') || (interpolated && c is '{' or '}' && Next(1) == c))
                    Copy(2);
                else if (interpolated && c == '{')
                    Hole(1);
                else
                {
                    Copy(1);
                    if (c == '"')
                        return;
                }
            }
        }

        private void Raw(int quotes, int dollars)
        {
            while (_at < source.Length)
            {
                if (Run('"') is > 0 and var closing)
                {
                    Copy(closing);
                    if (closing >= quotes)
                        return;
                }
                else if (dollars > 0 && Run('{') is var braces && braces >= dollars)
                {
                    Copy(braces - dollars);
                    Hole(dollars);
                }
                else
                {
                    Copy(1);
                }
            }
        }

        private void Hole(int braces)
        {
            Copy(braces);
            Code(braces);
            Copy(braces);
        }

        private int CharacterLength()
        {
            if (Next(1) != '\\')
                return Next(2) == '\'' ? 3 : 0;
            var end = source.IndexOf('\'', Math.Min(_at + 3, source.Length));
            return end < 0 ? 0 : end - _at + 1;
        }

        private char Next(int offset) => _at + offset < source.Length ? source[_at + offset] : '\0';

        private int Run(char c)
        {
            var length = 0;
            while (Next(length) == c)
                length++;
            return length;
        }

        private void Copy(int length)
        {
            length = Math.Min(length, source.Length - _at);
            Text.Append(source, _at, length);
            _at += length;
        }

        private void BlankUntil(int end)
        {
            for (end = end < 0 ? source.Length : end; _at < end; _at++)
                Text.Append(source[_at] == '\n' ? '\n' : ' ');
        }
    }
}
