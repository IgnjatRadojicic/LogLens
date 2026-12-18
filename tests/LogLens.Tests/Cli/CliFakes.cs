using System.Runtime.CompilerServices;
using LogLens.AI.Foundry;
using LogLens.Cli.Analysis;
using Microsoft.Extensions.AI;
using Spectre.Console;

namespace LogLens.Tests.Cli;

/// <summary>Fakes and helpers for the CLI tests: no model, no real console.</summary>
internal static class CliFakes
{
    public const string Good =
        """{"title": "Duplicate email on registration", "kind": "crash", "category": "database", "severity": "medium", "whatHappened": "Registering failed.", "likelyCause": "No check for the email.", "suggestedFix": "Check the email in RegisterAsync.", "confidence": "high"}""";

    public static ChatResponse Answer(string text) =>
        new(new ChatMessage(ChatRole.Assistant, text)) { FinishReason = ChatFinishReason.Stop, ModelId = "fake-model" };

    /// <summary>A console that writes plain text, wide enough that tables do not wrap.</summary>
    public static (IAnsiConsole Console, StringWriter Output) Console()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 200;
        return (console, output);
    }

    public static AnalyzeRequest Request(params string[] logs) =>
        new([.. logs.Select(LogSource.From)], FormatName: null, ConfigPath: null, UseModel: true, Top: 5, GroupSelector: null);
}

/// <summary>Answers in order (a <see cref="ChatResponse"/>, an exception, or a function of the token); counts calls.</summary>
internal sealed class FakeChatClient(params object[] answers) : IChatClient
{
    private readonly Queue<object> _answers = new(answers);

    public int Calls { get; private set; }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        return _answers.Dequeue() switch
        {
            ChatResponse response => Task.FromResult(response),
            Exception exception => Task.FromException<ChatResponse>(exception),
            Func<CancellationToken, Task<ChatResponse>> answer => answer(cancellationToken),
            var other => throw new InvalidOperationException($"Unexpected fake answer {other}."),
        };
    }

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

/// <summary>Starts a session around a <see cref="FakeChatClient"/>, or fails with <paramref name="failure"/>.</summary>
internal sealed class FakeModelHost(IChatClient? client, string? failure = null) : IModelHost
{
    public int Starts { get; private set; }

    public bool Disposed { get; private set; }

    public Task<IModelSession> StartAsync(IProgress<BackendProgress> progress, CancellationToken cancellationToken)
    {
        Starts++;
        progress.Report(new BackendProgress("Loading fake", 50));
        return failure is not null
            ? Task.FromException<IModelSession>(new ModelUnavailableException(failure))
            : Task.FromResult<IModelSession>(new Session(this, client!));
    }

    private sealed class Session(FakeModelHost host, IChatClient client) : IModelSession
    {
        public string Description => "fake-model on GPU (Fake)";

        public IChatClient ChatClient => client;

        public ValueTask DisposeAsync()
        {
            host.Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
