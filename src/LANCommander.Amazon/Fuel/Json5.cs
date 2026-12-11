using System.Text;

namespace LANCommander.Amazon.Fuel;

/// <summary>
/// Turns the JSON5 that fuel.json files are written in into plain JSON for System.Text.Json:
/// single-quoted strings and unquoted keys become double-quoted. Comments and trailing commas
/// are left in place – the reader is set to skip them.
/// </summary>
internal static class Json5
{
    public static string ToJson(string text)
    {
        var output = new StringBuilder(text.Length + 16);
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];

            // Comments are copied as they are, so quotes inside them aren't taken for strings.
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                var end = text.IndexOf('\n', i);
                end = end < 0 ? text.Length : end;
                output.Append(text, i, end - i);
                i = end;
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                output.Append(text, i, end - i);
                i = end;
                continue;
            }

            if (c is '"' or '\'')
            {
                i = CopyString(text, i, output);
                continue;
            }

            // Numbers are copied whole, so the "e" in 1e5 isn't taken for a key.
            if (char.IsAsciiDigit(c))
            {
                var start = i;

                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '.' or '+' or '-'))
                    i++;

                output.Append(text, start, i - start);
                continue;
            }

            if (IsIdentifierStart(c))
            {
                var start = i;

                while (i < text.Length && IsIdentifierPart(text[i]))
                    i++;

                var word = text[start..i];

                if (word is "true" or "false" or "null")
                    output.Append(word);
                else
                    output.Append('"').Append(word).Append('"');

                continue;
            }

            output.Append(c);
            i++;
        }

        return output.ToString();
    }

    /// <summary>Copies a string starting at <paramref name="start"/> as a double-quoted JSON string.</summary>
    /// <returns>The index after the closing quote.</returns>
    private static int CopyString(string text, int start, StringBuilder output)
    {
        var quote = text[start];
        var i = start + 1;

        output.Append('"');

        while (i < text.Length && text[i] != quote)
        {
            var c = text[i];

            if (c == '\\' && i + 1 < text.Length)
            {
                var next = text[i + 1];

                switch (next)
                {
                    case '\'':
                        output.Append('\'');         // \' needs no escape in JSON
                        break;
                    case '\n':
                        break;                       // line continuation
                    case '\r':
                        if (i + 2 < text.Length && text[i + 2] == '\n')
                            i++;
                        break;
                    default:
                        output.Append(c).Append(next);
                        break;
                }

                i += 2;
                continue;
            }

            if (c == '"')
                output.Append("\\\"");               // only possible inside '…'
            else
                output.Append(c);

            i++;
        }

        output.Append('"');

        return Math.Min(i + 1, text.Length);
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c is '_' or '$';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
