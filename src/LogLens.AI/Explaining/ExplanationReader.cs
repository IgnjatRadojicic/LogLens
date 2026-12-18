using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace LogLens.AI.Explaining;

/// <summary>
/// Reads the model's answer into an <see cref="Explanation"/>. Small models do not always answer with clean JSON:
/// they wrap it in ```json fences, add a sentence before or after it, change the case of a field name, or write a
/// list where a sentence was asked for. All of that is accepted. What is not: no JSON object at all, broken JSON
/// (e.g. an answer cut off at its token limit), or a missing text field. Then <c>ProblemExplainer</c> asks once more.
/// </summary>
public static class ExplanationReader
{
    /// <summary>The fields without which an explanation says nothing useful.</summary>
    private static readonly string[] RequiredText = ["title", "logShows", "likelyCause", "suggestedFix"];

    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <param name="answer">The model's whole answer text.</param>
    /// <param name="explanation">The explanation, when the answer could be read.</param>
    /// <param name="error">Why it could not be read, in words the model can be shown when it is asked again.</param>
    public static bool TryRead(
        string answer,
        [NotNullWhen(true)] out Explanation? explanation,
        [NotNullWhen(false)] out string? error)
    {
        explanation = null;
        if (FindObject(answer) is not { } json)
        {
            // An opening brace without a closing one: the answer was cut off, usually at its token limit.
            error = answer.Contains('{', StringComparison.Ordinal)
                ? "The answer's JSON object never ends: it was cut off."
                : "The answer contains no JSON object.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, Options);
        }
        catch (JsonException e)
        {
            error = $"The answer's JSON is invalid: {e.Message}";
            return false;
        }

        using (document)
        {
            var fields = Fields(document.RootElement);
            string? Text(string name) => fields.TryGetValue(Normalize(name), out var value) ? ToText(value) : null;

            // "logShows" was "whatHappened" before the prompt asked for the log first; both are read.
            string? Field(string name) => name == "logShows" ? Text("logShows") ?? Text("whatHappened") : Text(name);

            var missing = RequiredText.Where(name => string.IsNullOrWhiteSpace(Field(name))).ToList();
            if (missing.Count > 0)
            {
                error = $"The answer's JSON has no text for {string.Join(", ", missing)}.";
                return false;
            }

            explanation = new Explanation(
                Text("title")!,
                ToKind(Text("kind")),
                Text("category") is { Length: > 0 } category ? category.ToLowerInvariant() : "other",
                ToSeverity(Text("severity")),
                Field("logShows")!,
                Text("likelyCause")!,
                Text("suggestedFix")!,
                fields.TryGetValue(Normalize("evidenceLine"), out var line) ? ToLine(line) : 0);
            error = null;
            return true;
        }
    }

    /// <summary>A line number written as a number or as text ("7", "[7]"); 0 for anything else.</summary>
    private static int ToLine(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt32(out var number) && number > 0 => number,
        JsonValueKind.String when int.TryParse(value.GetString()?.Trim().Trim('[', ']'), out var number) && number > 0 => number,
        _ => 0,
    };

    /// <summary>Reads the likely cause from a cause-only answer (<c>Prompts/cause.md</c>).</summary>
    public static bool TryReadCause(string answer, [NotNullWhen(true)] out string? cause)
    {
        cause = null;
        if (FindObject(answer) is not { } json)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json, Options);
            var fields = Fields(document.RootElement);
            cause = fields.TryGetValue(Normalize("likelyCause"), out var value) ? ToText(value) : null;
            return !string.IsNullOrWhiteSpace(cause);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The first complete JSON object, from the first <c>{</c> to its own closing brace: drops code fences and any
    /// sentence around the object, even one with braces of its own ("replace {email} with the address"). When the
    /// object is broken or never closes, from the first <c>{</c> to the last <c>}</c>, so that parsing it says what
    /// is wrong. Null when there is no such pair.
    /// </summary>
    internal static string? FindObject(string answer)
    {
        var start = answer.IndexOf('{');
        if (start < 0)
        {
            return null;
        }

        if (FirstValueLength(answer.AsSpan(start)) is { } length)
        {
            return answer.Substring(start, length);
        }

        var end = answer.LastIndexOf('}');
        return end > start ? answer[start..(end + 1)] : null;
    }

    /// <summary>How many characters the JSON value at the start of <paramref name="text"/> takes; null when it is not complete and valid.</summary>
    private static int? FirstValueLength(ReadOnlySpan<char> text)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(text)];
        Encoding.UTF8.GetBytes(text, bytes);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        try
        {
            if (!reader.Read())
            {
                return null;
            }

            reader.Skip(); // to the object's own closing brace; whatever follows it is not read
            return Encoding.UTF8.GetCharCount(bytes.AsSpan(0, (int)reader.BytesConsumed));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The object's fields by normalized name, so "WhatHappened", "what_happened" and "whatHappened" all match.</summary>
    private static Dictionary<string, JsonElement> Fields(JsonElement root)
    {
        var fields = new Dictionary<string, JsonElement>();
        foreach (var property in root.EnumerateObject())
        {
            fields[Normalize(property.Name)] = property.Value;
        }

        return fields;
    }

    /// <summary>A field's value as text: a string as it is, a list of steps joined into one, a number or true/false as written.</summary>
    private static string? ToText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!.Trim(),
        JsonValueKind.Array => string.Join(" ", value.EnumerateArray().Select(ToText).Where(t => !string.IsNullOrWhiteSpace(t))),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => null,
    };

    private static ProblemKind ToKind(string? word) => Normalize(word) switch
    {
        "crash" => ProblemKind.Crash,
        "handledfailure" or "handled" => ProblemKind.HandledFailure,
        "expected" => ProblemKind.Expected,
        _ => ProblemKind.Unknown,
    };

    private static ProblemSeverity ToSeverity(string? word) => Normalize(word) switch
    {
        "low" => ProblemSeverity.Low,
        "medium" => ProblemSeverity.Medium,
        "high" => ProblemSeverity.High,
        "critical" => ProblemSeverity.Critical,
        _ => ProblemSeverity.Unknown,
    };


    /// <summary>Letters and digits only, lower case: "Handled-Failure", "handled_failure" and "handledFailure" become "handledfailure".</summary>
    private static string Normalize(string? word) =>
        string.Concat((word ?? "").Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
