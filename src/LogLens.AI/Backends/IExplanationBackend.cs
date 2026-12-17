using System.Diagnostics.CodeAnalysis;
using LogLens.AI.Foundry;

namespace LogLens.AI.Backends;

/// <summary>
/// One engine LogLens can get explanations from, before it is started: Foundry Local, Phi Silica, or a fake in the
/// tests. The selector goes down a list of these in order and starts the first one that can run.
/// </summary>
/// <remarks>
/// <para>
/// Two steps on purpose. <see cref="CanRun"/> is the cheap question ("is this possible here at all?") and loads
/// nothing; <see cref="StartAsync"/> does the expensive work (downloads, loading into GPU or NPU memory). Phi Silica
/// can answer the first one from Windows without loading anything; Foundry Local cannot, so it always says yes and
/// finds out in <see cref="StartAsync"/>.
/// </para>
/// <para>
/// What the engine is backed by stays hidden: the rest of LogLens only sees the <see cref="IBackendSession"/> it
/// returns, and through it an <c>IChatClient</c>.
/// </para>
/// </remarks>
public interface IExplanationBackend
{
    /// <summary>Short name for messages and the UI, e.g. <c>Phi Silica</c> or <c>Foundry Local</c>.</summary>
    string Name { get; }

    /// <summary>Whether this engine is possible on this PC and in this app, without starting it.</summary>
    /// <param name="reason">Why not, in words for the user; null when it can run.</param>
    /// <returns>True when <see cref="StartAsync"/> is worth trying.</returns>
    /// <remarks>Should not throw; the selector still treats an exception as "cannot run", with its message as reason.</remarks>
    bool CanRun([NotNullWhen(false)] out string? reason);

    /// <summary>Gets the engine ready and loaded. May take long the first time (downloads).</summary>
    /// <param name="progress">Steps to show while waiting, e.g. "Downloading …" with a percentage.</param>
    /// <param name="cancellationToken">Stops the start; the engine frees whatever it had loaded.</param>
    /// <returns>A started engine; dispose it to free the model.</returns>
    /// <exception cref="Exception">The engine could not be started; the message says why.</exception>
    Task<IBackendSession> StartAsync(IProgress<BackendProgress>? progress, CancellationToken cancellationToken);
}
