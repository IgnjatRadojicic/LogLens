using Microsoft.Extensions.AI;

namespace LogLens.AI.Backends;

/// <summary>
/// A started engine, as <see cref="IExplanationBackend.StartAsync"/> returns it: the model is loaded and answers
/// through <see cref="ChatClient"/>. Disposing it frees the model's memory.
/// </summary>
/// <remarks>
/// Async dispose because Foundry Local's cleanup (leaving the process the model runs in, and waiting
/// for it to end) can take a while; Phi Silica's cleanup is instant and simply finishes at once.
/// </remarks>
public interface IBackendSession : IAsyncDisposable
{
    /// <summary>
    /// Which model runs where, for the "which model" line in the CLI and the backend badge in the app, e.g.
    /// <c>Phi Silica on NPU</c> or <c>Phi-4-mini-instruct-generic-gpu:5 on GPU (WebGPU)</c>.
    /// </summary>
    string Description { get; }

    /// <summary>The loaded model, for <c>ProblemExplainer</c>. Valid until the session is disposed.</summary>
    IChatClient ChatClient { get; }

    /// <summary>
    /// Ends the session and waits until the model's memory is free, also while a stopped answer is still being written.
    /// False when it could not be freed. For a program that keeps running; one that is ending only needs to dispose.
    /// </summary>
    async Task<bool> UnloadAsync()
    {
        await DisposeAsync();
        return true;
    }
}
