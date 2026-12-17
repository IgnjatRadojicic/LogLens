using LogLens.AI.Backends;
using LogLens.AI.Foundry;
using Microsoft.Extensions.AI;

namespace LogLens.Cli.Analysis;

/// <summary>
/// <c>--mock</c>: a pretend model for trying the CLI without Foundry Local. It "downloads" and "loads" in a few
/// seconds and answers with <see cref="MockExplanationBackend"/>'s canned explanations.
/// </summary>
internal sealed class MockModelHost : IModelHost
{
    public async Task<IModelSession> StartAsync(IProgress<BackendProgress> progress, CancellationToken cancellationToken)
    {
        progress.Report(new BackendProgress("Starting the mock model", null));
        await Task.Delay(500, cancellationToken);
        for (var percent = 0; percent <= 100; percent += 20)
        {
            progress.Report(new BackendProgress("Downloading mock-phi-4-mini", percent));
            await Task.Delay(200, cancellationToken);
        }

        progress.Report(new BackendProgress("Loading mock-phi-4-mini on GPU (Mock)", null));
        await Task.Delay(500, cancellationToken);
        return new Session();
    }

    private sealed class Session : IModelSession
    {
        public string Description => MockExplanationBackend.Description;

        public IChatClient ChatClient { get; } = MockExplanationBackend.CreateChatClient();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
