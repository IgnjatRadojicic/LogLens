using LogLens.AI.Explaining;

namespace LogLens.Tests.AI;

public class ExplanationReaderTests
{
    /// <summary>The example answer from Prompts/explain.md.</summary>
    private const string PromptExample =
        """{"logShows": "UserService.RegisterAsync (line 42) failed 4 times: duplicate key on the unique constraint IX_Users_Email.", "likelyCause": "RegisterAsync inserts the user without checking for an existing email, or two sign-ups raced.", "suggestedFix": "Check for the email in RegisterAsync before inserting, and return 409 Conflict on SqlState 23505.", "evidenceLine": 3, "title": "Duplicate email on registration", "kind": "crash", "category": "database", "severity": "medium"}""";

    private const string Minimal =
        """{"title": "T", "whatHappened": "W", "likelyCause": "L", "suggestedFix": "S"}""";

    private static Explanation Read(string answer)
    {
        Assert.True(ExplanationReader.TryRead(answer, out var explanation, out var error), error);
        return explanation;
    }

    private static string Error(string answer)
    {
        Assert.False(ExplanationReader.TryRead(answer, out var explanation, out var error));
        Assert.Null(explanation);
        return error;
    }

    [Fact]
    public void The_prompts_own_example_answer_reads_into_every_field()
    {
        var explanation = Read(PromptExample);

        Assert.Equal(
            new Explanation(
                "Duplicate email on registration",
                ProblemKind.Crash,
                "database",
                ProblemSeverity.Medium,
                "UserService.RegisterAsync (line 42) failed 4 times: duplicate key on the unique constraint IX_Users_Email.",
                "RegisterAsync inserts the user without checking for an existing email, or two sign-ups raced.",
                "Check for the email in RegisterAsync before inserting, and return 409 Conflict on SqlState 23505.",
                3),
            explanation);
    }

    [Theory]
    [InlineData("```json\n{0}\n```")]
    [InlineData("Here is the analysis:\n{0}\nHope this helps.")]
    [InlineData("  {0}  ")]
    public void Fences_and_text_around_the_object_are_ignored(string wrapper) =>
        Assert.Equal("Duplicate email on registration", Read(wrapper.Replace("{0}", PromptExample, StringComparison.Ordinal)).Title);

    [Fact]
    public void Field_names_match_whatever_their_case_and_separators()
    {
        var explanation = Read("""{"Title": "T", "what_happened": "W", "LIKELY-CAUSE": "L", "SuggestedFix": "S", "Kind": "Crash"}""");

        Assert.Equal(("T", "W", "L", "S", ProblemKind.Crash),
            (explanation.Title, explanation.WhatHappened, explanation.LikelyCause, explanation.SuggestedFix, explanation.Kind));
    }

    [Fact]
    public void A_list_of_steps_becomes_one_text_and_text_is_trimmed()
    {
        var explanation = Read("""{"title": "  T  ", "whatHappened": "W", "likelyCause": "L", "suggestedFix": ["Check the email.", "", "Return 409."]}""");

        Assert.Equal("T", explanation.Title);
        Assert.Equal("Check the email. Return 409.", explanation.SuggestedFix);
    }

    [Fact]
    public void Trailing_commas_and_comments_are_accepted()
    {
        var explanation = Read("{\"title\": \"T\", // the title\n\"whatHappened\": \"W\", \"likelyCause\": \"L\", \"suggestedFix\": \"S\",}");

        Assert.Equal("S", explanation.SuggestedFix);
    }

    [Theory]
    [InlineData("crash", ProblemKind.Crash)]
    [InlineData("handled-failure", ProblemKind.HandledFailure)]
    [InlineData("Handled Failure", ProblemKind.HandledFailure)]
    [InlineData("handled_failure", ProblemKind.HandledFailure)]
    [InlineData("handled", ProblemKind.HandledFailure)]
    [InlineData("EXPECTED", ProblemKind.Expected)]
    [InlineData("bug", ProblemKind.Unknown)]
    public void Kind_words_are_read_whatever_their_spelling(string word, ProblemKind expected) =>
        Assert.Equal(expected, Read(Minimal.Replace("}", $", \"kind\": \"{word}\"}}", StringComparison.Ordinal)).Kind);

    [Theory]
    [InlineData("low", ProblemSeverity.Low)]
    [InlineData("Medium", ProblemSeverity.Medium)]
    [InlineData("HIGH", ProblemSeverity.High)]
    [InlineData("critical", ProblemSeverity.Critical)]
    [InlineData("fatal", ProblemSeverity.Unknown)]
    public void Severity_words_are_read_and_unknown_ones_do_not_fail(string word, ProblemSeverity expected) =>
        Assert.Equal(expected, Read(Minimal.Replace("}", $", \"severity\": \"{word}\"}}", StringComparison.Ordinal)).Severity);

    [Theory]
    [InlineData("7", 7)]
    [InlineData("\"7\"", 7)]
    [InlineData("\"[7]\"", 7)]
    [InlineData("0", 0)]
    [InlineData("-3", 0)]
    [InlineData("\"none\"", 0)]
    public void The_evidence_line_is_read_as_a_number_and_nothing_else_is_copied_yet(string value, int expected)
    {
        var explanation = Read(Minimal.Replace("}", $", \"evidenceLine\": {value}}}", StringComparison.Ordinal));

        Assert.Equal((expected, "", null), (explanation.EvidenceLine, explanation.EvidenceQuote, explanation.Evidence));
    }

    [Fact]
    public void LogShows_fills_what_happened_and_the_older_whatHappened_still_reads()
    {
        Assert.Equal("L1", Read("""{"title": "T", "logShows": "L1", "likelyCause": "L", "suggestedFix": "S"}""").WhatHappened);
        Assert.Equal("W", Read(Minimal).WhatHappened);
    }

    [Theory]
    [InlineData("""{"whatHappened": "W", "likelyCause": "Redis is down"}""", "Redis is down")]
    [InlineData("""Here it is: ```json {"LikelyCause": "Redis is down"} ```""", "Redis is down")]
    public void A_cause_only_answer_reads_its_cause(string answer, string expected)
    {
        Assert.True(ExplanationReader.TryReadCause(answer, out var cause));
        Assert.Equal(expected, cause);
    }

    [Theory]
    [InlineData("Sorry, I cannot help with that.")]
    [InlineData("""{"whatHappened": "W"}""")]
    [InlineData("""{"likelyCause": "cut off""")]
    public void A_cause_only_answer_without_a_cause_is_not_read(string answer) =>
        Assert.False(ExplanationReader.TryReadCause(answer, out _));

    [Fact]
    public void Missing_optional_fields_get_their_defaults()
    {
        var explanation = Read(Minimal);

        Assert.Equal((ProblemKind.Unknown, "other", ProblemSeverity.Unknown, 0),
            (explanation.Kind, explanation.Category, explanation.Severity, explanation.EvidenceLine));
    }

    [Fact]
    public void An_unlisted_category_is_kept_in_lower_case() =>
        Assert.Equal("caching", Read(Minimal.Replace("}", ", \"category\": \" Caching \"}", StringComparison.Ordinal)).Category);

    [Theory]
    [InlineData("")]
    [InlineData("The registration failed because the email already exists.")]
    public void An_answer_without_a_json_object_is_refused(string answer) =>
        Assert.Equal("The answer contains no JSON object.", Error(answer));

    [Theory]
    [InlineData(200)]
    [InlineData(1)]
    public void An_answer_cut_off_at_its_token_limit_is_refused_as_never_ending(int length) =>
        Assert.Equal("The answer's JSON object never ends: it was cut off.", Error("```json\n" + PromptExample[..length]));

    [Fact]
    public void Broken_json_is_refused_with_the_parsers_reason() =>
        Assert.StartsWith(
            "The answer's JSON is invalid:",
            Error("""{"title": "T" "whatHappened": "W", "likelyCause": "L", "suggestedFix": "S"}"""),
            StringComparison.Ordinal);

    [Fact]
    public void Missing_or_empty_text_fields_are_named()
    {
        var error = Error("""{"title": "T", "whatHappened": "  ", "suggestedFix": null, "kind": "crash"}""");

        Assert.Equal("The answer's JSON has no text for logShows, likelyCause, suggestedFix.", error);
    }

    [Theory]
    [InlineData("Sure! {\"title\": \"T\"} and done", "{\"title\": \"T\"}")]
    [InlineData("no braces", null)]
    [InlineData("{only open", null)]
    [InlineData("{\"title\": \"T\"}\n\nNote: replace {email} with the address.", "{\"title\": \"T\"}")]
    [InlineData("{\"a\": {\"b\": 1}, \"c\": \"}\"} then {x}", "{\"a\": {\"b\": 1}, \"c\": \"}\"}")]
    [InlineData("{\"title\": \"cut off} here", "{\"title\": \"cut off}")]
    public void FindObject_takes_the_first_complete_object(string answer, string? expected) =>
        Assert.Equal(expected, ExplanationReader.FindObject(answer));

    [Fact]
    public void A_note_with_braces_after_the_object_is_ignored() =>
        Assert.Equal(
            "Duplicate email on registration",
            Read(PromptExample + "\n\nNote: replace {email} with the user's address, and {id} with theirs.").Title);
}
