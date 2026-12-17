using LogLens.AI.Foundry;

namespace LogLens.AI.Backends;

/// <summary>
/// Picks the engine explanations come from: goes down a list in order of preference (e.g. Phi Silica, then Foundry
/// Local) and starts the first one that can run. The one layer above <see cref="VariantChooser"/>: this chooses
/// between engines, the chooser then picks a build of the model inside Foundry Local.
/// </summary>
/// <remarks>
/// <para>
/// An engine is skipped, with its reason noted, when <see cref="IExplanationBackend.CanRun"/> says no or throws, and
/// also when it said yes but <see cref="IExplanationBackend.StartAsync"/> then fails: a Copilot+ PC where Windows
/// cannot get Phi Silica ready still gets explanations from Foundry Local, and the reason stays visible in
/// <see cref="BackendSelection.Skipped"/>.
/// </para>
/// <para>
/// Cancellation is never a reason to try the next engine: once the caller cancels, the start stops.
/// </para>
/// <para>
/// Knows nothing about any real engine, so it is tested with fakes on any PC.
/// </para>
/// </remarks>
public static class BackendSelector
{
    /// <summary>Starts the first engine in <paramref name="backends"/> that can run.</summary>
    /// <param name="backends">The engines, most preferred first.</param>
    /// <param name="progress">Passed on to the engine being started.</param>
    /// <param name="cancellationToken">Stops the start; no further engine is tried.</param>
    /// <returns>The started engine, and the ones skipped before it with their reasons.</returns>
    /// <exception cref="ArgumentException">The list is empty.</exception>
    /// <exception cref="NoBackendAvailableException">No engine could be started; the message lists every reason.</exception>
    public static async Task<BackendSelection> StartFirstAsync(
        IReadOnlyList<IExplanationBackend> backends,
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (backends.Count == 0)
        {
            throw new ArgumentException("At least one engine is needed.", nameof(backends));
        }

        var skipped = new List<SkippedBackend>();
        foreach (var backend in backends)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!CanRun(backend, out var reason))
            {
                skipped.Add(new SkippedBackend(backend.Name, reason));
                continue;
            }

            try
            {
                var session = await backend.StartAsync(progress, cancellationToken);
                return new BackendSelection(session, skipped);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                skipped.Add(new SkippedBackend(backend.Name, e.Message));
            }
        }

        throw new NoBackendAvailableException(skipped);
    }

    /// <summary><see cref="IExplanationBackend.CanRun"/>, with an exception counted as "no" and its message as the reason.</summary>
    private static bool CanRun(IExplanationBackend backend, out string reason)
    {
        try
        {
            if (backend.CanRun(out var why))
            {
                reason = "";
                return true;
            }

            reason = why;
        }
        catch (Exception e)
        {
            reason = e.Message;
        }

        return false;
    }
}

/// <summary>What <see cref="BackendSelector.StartFirstAsync"/> ended with.</summary>
/// <param name="Session">The started engine; dispose it to free the model.</param>
/// <param name="Skipped">The engines tried before it and why each was not used, in order; empty when the first one started.</param>
public sealed record BackendSelection(IBackendSession Session, IReadOnlyList<SkippedBackend> Skipped);

/// <summary>An engine that was not used.</summary>
/// <param name="Name">The engine's <see cref="IExplanationBackend.Name"/>.</param>
/// <param name="Reason">Why, e.g. "this PC does not support Phi Silica (it needs a Copilot+ PC with an NPU)".</param>
public sealed record SkippedBackend(string Name, string Reason);

/// <summary>No engine could be started. The message names each engine and why; <see cref="Skipped"/> has the same as data.</summary>
public sealed class NoBackendAvailableException(IReadOnlyList<SkippedBackend> skipped)
    : Exception("No AI engine could be started:" + string.Concat(skipped.Select(s => $"\n- {s.Name}: {s.Reason}")))
{
    /// <summary>Each engine and why it was not used, in the order they were tried.</summary>
    public IReadOnlyList<SkippedBackend> Skipped { get; } = skipped;
}
