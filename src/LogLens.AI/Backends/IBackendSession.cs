using Microsoft.Extensions.AI;

namespace LogLens.AI.Backends;

/// <summary>
/// A started engine, as <see cref="IExplanationBackend.StartAsync"/> returns it: the model is loaded and answers
/// through <see cref="ChatClient"/>. Disposing it frees the model's memory.
/// </summary>
/// <remarks>
/// Async dispose because Foundry Local's cleanup (unloading the model, stopping its web service) talks to another
/// process and can take a while; Phi Silica's cleanup is instant and simply finishes at once.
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
}
