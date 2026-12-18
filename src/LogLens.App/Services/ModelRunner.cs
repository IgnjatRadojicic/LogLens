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
    private Task<bool> _unloading = Task.FromResult(true);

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
        await _unloading.WaitAsync(cancellationToken); // the old model's memory first, or two models would be loaded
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

    /// <summary>
    /// Frees the model while the app stays open, which takes a few seconds: the model's host has to end. False when the
    /// memory could not be freed.
    /// </summary>
    public Task<bool> UnloadAsync()
    {
        if (TakeSession() is { } session)
        {
            _unloading = Task.Run(session.UnloadAsync);
        }

        return _unloading;
    }

    /// <summary>For closing the app: does not wait for a stopped answer, since the model's host ends after LogLens.</summary>
    public async ValueTask DisposeAsync()
    {
        if (TakeSession() is { } session)
        {
            await Task.Run(async () => await session.DisposeAsync());
        }
    }

    private IBackendSession? TakeSession()
    {
        var session = _session;
        _session = null;
        _explainer = null;
        return session;
    }
}
