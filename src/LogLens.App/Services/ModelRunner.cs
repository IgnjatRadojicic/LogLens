using LogLens.AI.Backends;
using LogLens.AI.Explaining;
using LogLens.AI.Foundry;
using LogLens.AI.Windows;
using LogLens.Core.Grouping;

namespace LogLens.App.Services;

/// <summary>
/// The loaded model, if any: starts the first engine that can run (<see cref="BackendSelector"/>), answers one group
/// at a time, and frees the model's memory when unloaded. The heavy work runs on the thread pool, so the window stays
/// responsive while Foundry Local loads a 3.7 GB model.
/// </summary>
public sealed class ModelRunner : IAsyncDisposable
{
    /// <summary><c>LOGLENS_MOCK=1</c>: the canned-answer engine instead of a real one, for trying the app quickly.</summary>
    public const string MockEnvironmentVariable = "LOGLENS_MOCK";

    private IBackendSession? _session;
    private ProblemExplainer? _explainer;

    public static bool IsMock => Environment.GetEnvironmentVariable(MockEnvironmentVariable) == "1";

    public bool IsLoaded => _session is not null;

    public string? Description => _session?.Description;

    /// <summary>The engines to try, in order, for the backend dropdown's choice.</summary>
    public static IReadOnlyList<IExplanationBackend> Backends(BackendChoice choice, bool allowCpu)
    {
        if (IsMock)
        {
            return [new MockExplanationBackend()];
        }

        var foundry = new FoundryExplanationBackend(FoundryLocalSettings.FromEnvironment() with { AllowCpu = allowCpu });
        var phiSilica = new PhiSilicaExplanationBackend();
        return choice switch
        {
            BackendChoice.PhiSilica => [phiSilica],
            BackendChoice.FoundryLocal => [foundry],
            _ => [phiSilica, foundry],
        };
    }

    /// <exception cref="NoBackendAvailableException">No engine could start; it lists why for each.</exception>
    public async Task<BackendSelection> StartAsync(
        IReadOnlyList<IExplanationBackend> backends, IProgress<BackendProgress> progress, CancellationToken cancellationToken)
    {
        var selection = await Task.Run(() => BackendSelector.StartFirstAsync(backends, progress, cancellationToken), cancellationToken);
        _session = selection.Session;
        _explainer = new ProblemExplainer(selection.Session.ChatClient);
        return selection;
    }

    public Task<ExplanationResult> ExplainAsync(ErrorGroup group, CancellationToken cancellationToken)
    {
        var explainer = _explainer ?? throw new InvalidOperationException("The model is not loaded.");
        return Task.Run(() => explainer.ExplainAsync(group, cancellationToken), cancellationToken);
    }

    /// <summary>The double-check of an explained group, off the UI thread.</summary>
    public Task<Evidence> DoubleCheckAsync(ErrorGroup group, Explanation explanation, CancellationToken cancellationToken)
    {
        var explainer = _explainer ?? throw new InvalidOperationException("The model is not loaded.");
        return Task.Run(() => explainer.DoubleCheckAsync(group, explanation, cancellationToken), cancellationToken);
    }

    /// <summary>Frees the model. Foundry Local's cleanup talks to its host and can take a few seconds.</summary>
    public async ValueTask UnloadAsync()
    {
        var session = _session;
        _session = null;
        _explainer = null;
        if (session is not null)
        {
            await Task.Run(async () => await session.DisposeAsync());
        }
    }

    public ValueTask DisposeAsync() => UnloadAsync();
}
