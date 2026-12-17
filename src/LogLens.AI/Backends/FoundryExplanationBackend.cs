using System.Diagnostics.CodeAnalysis;
using LogLens.AI.Foundry;

namespace LogLens.AI.Backends;

/// <summary>Foundry Local as an engine for <see cref="BackendSelector"/>.</summary>
public sealed class FoundryExplanationBackend(FoundryLocalSettings settings) : IExplanationBackend
{
    public string Name => "Foundry Local";

    /// <summary>Always true: Foundry has no cheap check, it finds out by starting.</summary>
    public bool CanRun([NotNullWhen(false)] out string? reason)
    {
        reason = null;
        return true;
    }

    public async Task<IBackendSession> StartAsync(IProgress<BackendProgress>? progress, CancellationToken cancellationToken) =>
        await FoundryLocalBackend.StartAsync(settings, progress, cancellationToken);
}
