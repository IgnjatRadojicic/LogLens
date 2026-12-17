using LogLens.AI.Foundry;
using Microsoft.Extensions.AI;

namespace LogLens.Cli.Analysis;

/// <summary>Starts the model the explanations come from. Foundry Local in the app, a fake in the tests.</summary>
internal interface IModelHost
{
    /// <exception cref="ModelUnavailableException">No model could be started; the message says why.</exception>
    Task<IModelSession> StartAsync(IProgress<BackendProgress> progress, CancellationToken cancellationToken);
}

/// <summary>A started model. Disposing it stops the model and frees its memory.</summary>
internal interface IModelSession : IAsyncDisposable
{
    /// <summary>Which model runs where, e.g. <c>Phi-4-mini-instruct-generic-gpu:5 on GPU (WebGPU)</c>.</summary>
    string Description { get; }

    IChatClient ChatClient { get; }
}

/// <summary>The model could not be started, or stopped answering: the report goes on without explanations.</summary>
internal sealed class ModelUnavailableException(string message) : Exception(message);

/// <summary>Foundry Local, through <see cref="FoundryLocalBackend"/>.</summary>
/// <param name="settings">
/// Model and folders; <c>--model</c> is already in <see cref="FoundryLocalSettings.RequestedVariantId"/> and
/// <c>--cpu</c> in <see cref="FoundryLocalSettings.AllowCpu"/>, so the chooser skips a CPU variant before loading it.
/// </param>
internal sealed class FoundryModelHost(FoundryLocalSettings settings) : IModelHost
{
    public async Task<IModelSession> StartAsync(IProgress<BackendProgress> progress, CancellationToken cancellationToken)
    {
        FoundryLocalBackend backend;
        try
        {
            backend = await FoundryLocalBackend.StartAsync(settings, progress, cancellationToken);
        }
        catch (FoundryLocalUnavailableException e)
        {
            throw new ModelUnavailableException(e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new ModelUnavailableException($"Foundry Local could not be started: {e.Message}");
        }

        return new Session(backend);
    }

    private sealed class Session(FoundryLocalBackend backend) : IModelSession
    {
        public string Description { get; } = $"{backend.Variant.Id} on {FoundryLocalBackend.Describe(backend.Variant)}";

        public IChatClient ChatClient => backend.ChatClient;

        public ValueTask DisposeAsync() => backend.DisposeAsync();
    }
}
