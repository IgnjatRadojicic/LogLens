using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LogLens.AI.Explaining;
using LogLens.AI.Foundry;
using Microsoft.Extensions.AI;

namespace LogLens.AI.Backends;

/// <summary>
/// A pretend engine for trying LogLens without a real model: the CLI's hidden <c>--mock</c> and the app's
/// <c>LOGLENS_MOCK=1</c>. It "downloads" and "loads" in a few seconds and answers with canned explanations, chosen by
/// the exception the prompt names first. The answer for a FileNotFoundException is unreadable on purpose, to show a
/// group the model could not explain.
/// </summary>
public sealed class MockExplanationBackend : IExplanationBackend
{
    public const string Description = "mock-phi-4-mini on GPU (Mock) — canned answers, not a real model";

    private static readonly TimeSpan AnswerDelay = TimeSpan.FromMilliseconds(900);

    public string Name => "Mock";

    public bool CanRun([NotNullWhen(false)] out string? reason)
    {
        reason = null;
        return true;
    }

    public async Task<IBackendSession> StartAsync(IProgress<BackendProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new BackendProgress("Starting the mock model", null));
        await Task.Delay(500, cancellationToken);
        for (var percent = 0; percent <= 100; percent += 20)
        {
            progress?.Report(new BackendProgress("Downloading mock-phi-4-mini", percent));
            await Task.Delay(200, cancellationToken);
        }

        progress?.Report(new BackendProgress("Loading mock-phi-4-mini on GPU (Mock)", null));
        await Task.Delay(500, cancellationToken);
        return new Session();
    }

    /// <summary>The canned-answer client on its own, for hosts that run their own start-up steps.</summary>
    public static IChatClient CreateChatClient() => new Client();

    private sealed class Session : IBackendSession
    {
        public string Description => MockExplanationBackend.Description;

        public IChatClient ChatClient { get; } = new Client();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Client : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            await Task.Delay(AnswerDelay, cancellationToken);
            var prompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
            // the kind check's questions: every canned problem is a real failure, so its kind stays
            if (prompt.EndsWith(EvidenceChecker.DeliberateQuestion, StringComparison.Ordinal))
            {
                return Reply("No.");
            }

            if (prompt.EndsWith(EvidenceChecker.BrokenQuestion, StringComparison.Ordinal))
            {
                return Reply("Yes.");
            }

            // the evidence check's question
            if (prompt.EndsWith(EvidenceChecker.StatedQuestion, StringComparison.Ordinal))
            {
                return Reply("Yes.");
            }

            var match = Answers
                .Select(a => (a.Keyword, a.Answer, Position: prompt.IndexOf(a.Keyword, StringComparison.Ordinal)))
                .Where(a => a.Position >= 0)
                .OrderBy(a => a.Position) // the group's own exception comes before the "logged just before" lines
                .FirstOrDefault();
            var answer = match.Answer ?? Generic;

            // -1 stands for "the labelled line that holds the keyword"
            var line = Regex.Match(prompt, $@"^\[(\d+)\] .*{Regex.Escape(match.Keyword ?? "\0")}", RegexOptions.Multiline);
            return Reply(answer.Replace("\"evidenceLine\": -1", $"\"evidenceLine\": {(line.Success ? line.Groups[1].Value : "0")}", StringComparison.Ordinal));
        }

        private static ChatResponse Reply(string text) =>
            new(new ChatMessage(ChatRole.Assistant, text)) { ModelId = "mock-phi-4-mini", FinishReason = ChatFinishReason.Stop };

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private const string Generic =
        """{"title": "Repeated warning from the app", "kind": "handled-failure", "category": "other", "severity": "low", "logShows": "The app logged the same warning several times and carried on.", "likelyCause": "A lookup or check that fails now and then; the log alone does not say why.", "suggestedFix": "Find where the message is logged and decide whether it needs handling or a lower level.", "evidenceLine": 0}""";

    private static readonly (string Keyword, string Answer)[] Answers =
    [
        ("SmtpException", """{"title": "Digest emails rejected by the mail server", "kind": "handled-failure", "category": "external-service", "severity": "medium", "logShows": "DigestEmailJob could not send digest emails six times: the SMTP server answered that the mailbox was unavailable.", "likelyCause": "The mail server is throttling or temporarily refusing mail (4.2.1 is a temporary error), not a bug in the job.", "suggestedFix": "Retry SendAsync with backoff for 4xx SMTP replies, and alert only when retries are exhausted.", "evidenceLine": -1}"""),
        ("NullReferenceException", """{"title": "Order total fails on a missing relation", "kind": "crash", "category": "code-bug", "severity": "high", "logShows": "Requests for an order's total failed four times with a NullReferenceException in OrderService.CalculateTotal.", "likelyCause": "CalculateTotal uses an optional relation of the order (such as its customer or lines) without checking it was loaded.", "suggestedFix": "Include the relation in the query used by OrdersController.GetTotal, or check it for null in CalculateTotal and return 404.", "evidenceLine": 0}"""),
        ("HttpRequestException", """{"title": "Payment capture rejected with 422", "kind": "crash", "category": "external-service", "severity": "critical", "logShows": "PaymentClient.CaptureAsync got 422 Unprocessable Entity from the payment provider, so the payment was not captured.", "likelyCause": "The capture request carries data the provider refuses, such as an amount or currency that does not match the authorization.", "suggestedFix": "Log the provider's error body in CaptureAsync and validate the amount against the authorization before capturing.", "evidenceLine": 0}"""),
        ("PostgresException", """{"title": "Duplicate email on registration", "kind": "crash", "category": "database", "severity": "medium", "logShows": "Saving a new user failed because the database already has a user with that email (unique constraint, SqlState 23505).", "likelyCause": "UserRepository inserts without checking for an existing email, or two sign-ups for the same email raced.", "suggestedFix": "Check for the email before inserting, and catch DbUpdateException with SqlState 23505 to return 409 Conflict.", "evidenceLine": -1}"""),
        ("FileNotFoundException", "Sorry, I cannot help with that."), // unreadable on purpose: shows the facts panel
        ("TimeoutException", """{"title": "Sales report times out loading data", "kind": "crash", "category": "infrastructure", "severity": "medium", "logShows": "Building the sales report failed because reading sales data timed out.", "likelyCause": "ReportBuilder.LoadSales reads a large range in one query that runs longer than the command timeout.", "suggestedFix": "Page the query in LoadSales or raise its command timeout, and add an index on the sale date.", "evidenceLine": 0}"""),
    ];
}
