using System.Text;
using System.Text.RegularExpressions;

namespace LogLens.Core.Grouping;

/// <summary>
/// Turns a rendered log message back into something close to its template, so messages that differ only in their
/// values group together: <c>Payment capture failed for order 1043</c> becomes <c>Payment capture failed for order {n}</c>.
/// Used for formats that do not keep the template (ILogger simple, Serilog text, NLog...).
/// </summary>
public static partial class MessageNormalizer
{
    public static string Normalize(string message)
    {
        var text = CollapseJson(message.Split('\n')[0]);
        text = GuidRegex().Replace(text, "{guid}");
        text = UrlRegex().Replace(text, "{url}");
        text = EmailRegex().Replace(text, "{email}");
        text = DateTimeRegex().Replace(text, "{date}");
        text = TimeRegex().Replace(text, "{time}");
        text = SingleQuotedRegex().Replace(text, "'{*}'");
        text = DoubleQuotedRegex().Replace(text, "\"{*}\"");
        text = HexRegex().Replace(text, "{hex}");
        text = NumberRegex().Replace(text, "{n}");
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    /// <summary>
    /// Replaces each JSON object, and each array of objects or strings, with <c>{json}</c>: a logged API response
    /// (<c>PayPal create order failed: {"name":"UNPROCESSABLE_ENTITY",...}</c>) must not make every event unique.
    /// Brackets inside JSON strings are skipped; unbalanced brackets are left alone.
    /// </summary>
    internal static string CollapseJson(string text)
    {
        var result = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if ((c == '{' || c == '[') && TryFindClosing(text, i, out var end) && LooksLikeJson(text, i, end))
            {
                result.Append("{json}");
                i = end + 1;
            }
            else
            {
                result.Append(c);
                i++;
            }
        }

        return result.ToString();
    }

    private static bool LooksLikeJson(string text, int start, int end)
    {
        var inner = text.AsSpan(start + 1, end - start - 1).TrimStart();
        return text[start] == '{'
            ? inner.Length > 0 && (inner[0] == '"' || inner[0] == '}')
            : inner.Length > 0 && (inner[0] == '{' || inner[0] == '"');
    }

    private static bool TryFindClosing(string text, int start, out int end)
    {
        var depth = 0;
        var inString = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
            }
            else if (c == '"')
            {
                inString = true;
            }
            else if (c is '{' or '[')
            {
                depth++;
            }
            else if (c is '}' or ']' && --depth == 0)
            {
                end = i;
                return true;
            }
        }

        end = -1;
        return false;
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"\bhttps?://[^\s'""]+")]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"\b[\w.+-]+@[\w-]+(?:\.[\w-]+)+\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?)?")]
    private static partial Regex DateTimeRegex();

    // Also matches TimeSpans such as 00:00:31 and 1.02:00:00.
    [GeneratedRegex(@"\b(?:\d+\.)?\d{1,2}:\d{2}:\d{2}(?:\.\d+)?\b")]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"'[^']*'")]
    private static partial Regex SingleQuotedRegex();

    [GeneratedRegex(@"""[^""]*""")]
    private static partial Regex DoubleQuotedRegex();

    // 0x1F, and long hex runs such as hashes and tokens (at least 16 characters, at least one digit).
    [GeneratedRegex(@"\b0x[0-9a-fA-F]+\b|\b(?=[0-9a-fA-F]*\d)[0-9a-fA-F]{16,}\b")]
    private static partial Regex HexRegex();

    // Whole numbers only: the 2 in "Http2" or "IX_Users_Email2" is part of a word and stays.
    [GeneratedRegex(@"(?<![\w.])-?\d+(?:[.,]\d+)*(?![\w])")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
