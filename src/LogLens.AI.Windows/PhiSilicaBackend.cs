using System.Diagnostics.CodeAnalysis;
using LogLens.AI.Backends;
using LogLens.AI.Foundry;
using Microsoft.Extensions.AI;
using Microsoft.Windows.AI;
using Microsoft.Windows.AI.Text;

namespace LogLens.AI.Windows;

/// <summary>
/// Gets Phi Silica, the small language model built into Windows on Copilot+ PCs, running on the NPU and hands it out
/// as an <see cref="IChatClient"/>. Shaped like <c>FoundryLocalBackend</c> on purpose (<see cref="StartAsync"/>,
/// <see cref="ChatClient"/>, dispose), so the two can later share one interface and a selector can pick between them.
/// </summary>
/// <remarks>
/// <para>
/// The steps, all done by Windows: <see cref="LanguageModel.GetReadyState"/> says whether this PC can run Phi Silica
/// at all; <see cref="LanguageModel.EnsureReadyAsync"/> downloads or prepares it when it can but is not ready yet;
/// <see cref="LanguageModel.CreateAsync"/> loads it. Unlike Foundry, LogLens chooses no variant and manages no host:
/// there is one model, and Windows owns it.
/// </para>
/// <para>
/// Phi Silica needs package identity and the <c>systemAIModels</c> capability, so only the installed (MSIX) LogLens
/// app can use it; the CLI stays on Foundry Local. Tested on the development PC (no NPU) on 2026-12-17: a plain exe
/// gets <see cref="AIFeatureReadyState.CapabilityMissing"/>, the installed unsigned MSIX gets
/// <see cref="AIFeatureReadyState.NotSupportedOnCurrentSystem"/>. Both are a plain no from <see cref="CanRun"/>, and
/// LogLens falls back to Foundry Local. Whether Phi Silica answers in an unsigned package needs a Copilot+ PC to check.
/// </para>
/// </remarks>
public sealed class PhiSilicaBackend : IBackendSession
{
    private readonly LanguageModel _model;

    private PhiSilicaBackend(LanguageModel model)
    {
        _model = model;
        ChatClient = new PhiSilicaChatClient(model);
    }

    /// <summary>The loaded model, for the rest of LogLens.</summary>
    public IChatClient ChatClient { get; }

    /// <inheritdoc/>
    public string Description => "Phi Silica on NPU";

    /// <summary>
    /// Whether this PC can run Phi Silica, without loading it. A model that is supported but not downloaded yet counts
    /// as yes: <see cref="StartAsync"/> gets it ready.
    /// </summary>
    /// <param name="reason">Why not, for the user; null when it can run.</param>
    /// <remarks>
    /// Never throws. On a PC without the Windows App SDK runtime or without these APIs, merely asking fails (for
    /// example "class not registered"); that is a plain no, with the error as the reason.
    /// </remarks>
    public static bool CanRun([NotNullWhen(false)] out string? reason)
    {
        AIFeatureReadyState state;
        try
        {
            state = LanguageModel.GetReadyState();
        }
        catch (Exception e)
        {
            reason = $"Windows AI is not available here: {e.Message}";
            return false;
        }

        reason = state switch
        {
            AIFeatureReadyState.Ready or AIFeatureReadyState.NotReady => null,
            AIFeatureReadyState.CapabilityMissing => "this app has no package identity (Phi Silica works only in the installed LogLens app)",
            AIFeatureReadyState.NotSupportedOnCurrentSystem => "this PC does not support Phi Silica (it needs a Copilot+ PC with an NPU)",
            AIFeatureReadyState.DisabledByUser => "Phi Silica is turned off in Windows settings",
            _ => $"Phi Silica is not ready: {state}",
        };
        return reason is null;
    }

    /// <summary>
    /// Gets Phi Silica ready if needed (Windows may download it once) and loads it.
    /// </summary>
    /// <exception cref="PhiSilicaUnavailableException">
    /// This PC cannot run it, Windows could not get it ready, or it failed to load; the message says why.
    /// </exception>
    public static async Task<PhiSilicaBackend> StartAsync(
        IProgress<BackendProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!CanRun(out var reason))
        {
            throw new PhiSilicaUnavailableException($"Phi Silica cannot run: {reason}.");
        }

        if (LanguageModel.GetReadyState() == AIFeatureReadyState.NotReady)
        {
            progress?.Report(new BackendProgress("Getting Phi Silica ready (Windows downloads it once)", Percent: null));
            var ready = await LanguageModel.EnsureReadyAsync().AsTask(cancellationToken);
            if (ready.Status != AIFeatureReadyResultState.Success)
            {
                throw new PhiSilicaUnavailableException(
                    $"Windows could not get Phi Silica ready: {ready.ErrorDisplayText}", ready.ExtendedError);
            }
        }

        progress?.Report(new BackendProgress("Loading Phi Silica", Percent: null));
        try
        {
            var model = await LanguageModel.CreateAsync().AsTask(cancellationToken);
            return new PhiSilicaBackend(model);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new PhiSilicaUnavailableException($"Phi Silica failed to load: {e.Message}", e);
        }
    }

    /// <summary>Frees the model. Windows keeps Phi Silica installed; only this app's copy in memory goes.</summary>
    public ValueTask DisposeAsync()
    {
        _model.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Phi Silica cannot be used on this PC, or stopped answering; the message says why.</summary>
public sealed class PhiSilicaUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
