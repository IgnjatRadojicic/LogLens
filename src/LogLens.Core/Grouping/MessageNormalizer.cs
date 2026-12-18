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
    /// <param name="keepPorts">Keep the port in <c>localhost:6379</c>: for messages that name the server that could not be reached.</param>
    public static string Normalize(string message, bool keepPorts = false)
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
        text = NumberRegex().Replace(text, number => IsStatusCode(text, number) || (keepPorts && IsPort(text, number)) ? number.Value : "{n}");
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    /// <summary>
    /// The key of a failure logged without an exception: <see cref="Normalize"/>, then every word that still looks
    /// like a value becomes <c>{*}</c>, so <c>Rate limit hit on /api/auth/login by ip:::1</c> and <c>... on
    /// /api/auth/refresh by u:{guid}</c> share <c>Rate limit hit on {*} by {*}</c>. A value-like word has a
    /// <c>/ \ : @ .</c> inside, or a digit, unless it is a plain name such as <c>Http2</c>. Plain words stay, so
    /// "send email" and "send sms" are two problems, and so do the status codes <see cref="Normalize"/> keeps.
    /// </summary>
    public static string Shape(string message) =>
        string.Join(' ', Normalize(message).Split(' ').Select(ShapeWord));

    private static string ShapeWord(string word)
    {
        var core = word.Trim(WordEdges);
        var isPlaceholder = core.Length > 2 && core[0] == '{' && core[^1] == '}' && core.IndexOfAny(['{', '}'], 1, core.Length - 2) < 0;
        if (core.Length == 0 || isPlaceholder || core.All(char.IsAsciiDigit) || !LooksLikeValue(core))
        {
            return word;
        }

        var start = word.IndexOf(core, StringComparison.Ordinal);
        return string.Concat(word.AsSpan(0, start), "{*}", word.AsSpan(start + core.Length));
    }

    private static bool LooksLikeValue(string word) =>
        word.IndexOfAny(['/', '\\', ':', '@', '.']) >= 0
        || (word.Any(char.IsAsciiDigit) && !PlainNameRegex().IsMatch(word));

    private static readonly char[] WordEdges = ['.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '\'', '"'];

    /// <summary>
    /// The values in a text, as written: what <see cref="Normalize"/> replaces that can tie one log line to another
    /// (GUIDs, emails, quoted text, long hex runs, numbers), when it is 3 characters or longer. Small numbers ("attempt
    /// 1 of 3") would tie everything together, and so would dates, times and HTTP status codes, which are left out.
    /// </summary>
    public static IReadOnlySet<string> Values(string text)
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        text = CollapseJson(text);
        text = DateTimeRegex().Replace(text, " ");
        text = TimeRegex().Replace(text, " ");
        text = Take(GuidRegex(), text, match => match.Value);
        text = Take(EmailRegex(), text, match => match.Value);
        text = Take(SingleQuotedRegex(), text, match => match.Value[1..^1].Trim());
        text = Take(DoubleQuotedRegex(), text, match => match.Value[1..^1].Trim());
        text = Take(HexRegex(), text, match => match.Value);
        foreach (Match number in NumberRegex().Matches(text))
        {
            if (number.Value.Count(char.IsAsciiDigit) >= 3 && !IsStatusCode(text, number))
            {
                values.Add(number.Value);
            }
        }

        return values;

        // Collects the matches, then blanks them so that the next patterns do not find their parts again.
        string Take(Regex regex, string current, Func<Match, string> value) =>
            regex.Replace(current, match =>
            {
                if (value(match) is { Length: >= 3 } found)
                {
                    values.Add(found);
                }

                return " ";
            });
    }

    /// <summary>
    /// An HTTP status code is part of the problem, not a value: "PayPal returned 404" and "PayPal returned 500" are
    /// two problems. A number counts as one when it is 100 to 599 and follows a word such as status, code,
    /// returned, HTTP or success (.NET's "Response status code does not indicate success: 404").
    /// </summary>
    private static bool IsStatusCode(string text, Match number) =>
        number.Length == 3
        && number.Value.All(char.IsAsciiDigit)
        && number.Value[0] is >= '1' and <= '5'
        && StatusContextRegex().IsMatch(text.AsSpan(0, number.Index));

    /// <summary>A port: up to 5 digits right after a host and a colon, as in <c>localhost:6379</c> or <c>[::1]:5432</c>.</summary>
    private static bool IsPort(string text, Match number) =>
        number.Length <= 5
        && number.Value.All(char.IsAsciiDigit)
        && number.Index >= 2
        && text[number.Index - 1] == ':'
        && (char.IsLetterOrDigit(text[number.Index - 2]) || text[number.Index - 2] == ']');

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

    // Not after a letter: the apostrophe in "Couldn't find 'a.json'" does not open a quote.
    [GeneratedRegex(@"(?<!\w)'[^']*'")]
    private static partial Regex SingleQuotedRegex();

    [GeneratedRegex(@"""[^""]*""")]
    private static partial Regex DoubleQuotedRegex();

    // 0x1F, and long hex runs such as hashes and tokens (at least 16 characters, at least one digit).
    [GeneratedRegex(@"\b0x[0-9a-fA-F]+\b|\b(?=[0-9a-fA-F]*\d)[0-9a-fA-F]{16,}\b")]
    private static partial Regex HexRegex();

    // Whole numbers only: the 2 in "Http2" or "IX_Users_Email2" is part of a word and stays. A unit right after the
    // number stays as written: "1500ms" and "1.5s" become "{n}ms" and "{n}s".
    [GeneratedRegex(@"(?<![\w.])-?\d+(?:[.,]\d+)*(?=(?i:ms|us|ns|secs|sec|s|mins|min|m|hrs|hr|h|d|kib|mib|gib|tib|kb|mb|gb|tb|b)?(?!\w))")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"\b(?:status|code|returned|responded(?: with)?|HTTP(?:/\d(?:\.\d)?)?|success)[\s:=(]*$", RegexOptions.IgnoreCase)]
    private static partial Regex StatusContextRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*$")]
    private static partial Regex PlainNameRegex();
}
