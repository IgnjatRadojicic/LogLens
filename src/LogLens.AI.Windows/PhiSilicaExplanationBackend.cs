using System.Diagnostics.CodeAnalysis;
using LogLens.AI.Backends;
using LogLens.AI.Foundry;

namespace LogLens.AI.Windows;

/// <summary>Phi Silica as an engine for <see cref="BackendSelector"/>.</summary>
public sealed class PhiSilicaExplanationBackend : IExplanationBackend
{
    public string Name => "Phi Silica";

    public bool CanRun([NotNullWhen(false)] out string? reason) => PhiSilicaBackend.CanRun(out reason);

    public async Task<IBackendSession> StartAsync(IProgress<BackendProgress>? progress, CancellationToken cancellationToken) =>
        await PhiSilicaBackend.StartAsync(progress, cancellationToken);
}
