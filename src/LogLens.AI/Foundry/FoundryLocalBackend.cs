using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using LogLens.AI.Backends;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI;

namespace LogLens.AI.Foundry;

/// <summary>
/// Gets a Foundry Local model running and hands it out as an <see cref="IChatClient"/>. It ties Part 1 together: it
/// reads the catalog and this machine's providers, lets <see cref="VariantChooser"/> decide the order, then goes down
/// that order (register the provider, download the model, load it, ask one test question) until one variant answers,
/// and remembers what happened in <see cref="VariantMemory"/>.
/// </summary>
/// <remarks>
/// <para>
/// How LogLens talks to the model: the SDK starts Foundry's host (<c>foundry-local-host.exe</c>, shipped in the SDK's
/// NuGet package) as a separate process, the model runs there, and LogLens asks it questions through the host's
/// OpenAI-compatible web service on <c>127.0.0.1</c>, with Microsoft's OpenAI client. Nothing leaves the machine.
/// </para>
/// <para>
/// Why not the SDK's in-process <c>ChatSession</c>: it reserves the KV cache (the model's memory of the tokens so
/// far) for the model's whole context up front, 131,072 tokens or about 16 GB for Phi-4-mini, and ignores the
/// requested answer length. On a 4 GB GPU that crashes or spills into shared memory (about 3 instead of 30 tokens a
/// second). The web service reserves only prompt + max tokens. Reported in
/// https://github.com/microsoft/Foundry-Local/issues/1207; when it is fixed, <c>ChatSession</c> works again.
/// </para>
/// <para>
/// Why the separate host: a native crash (e.g. the GPU running out of memory) then ends the host, not LogLens. LogLens
/// gets an ordinary exception, remembers the variant as crashed and says so; other variants are tried on the next
/// start, which gets a new host. Ending the host is also the only way to free the model's memory: after the SDK's own
/// unload, the WebGPU provider keeps it, and the next load comes on top (measured: 4.2, then 8, then 9.2 GB).
/// </para>
/// <para>
/// Everything here has real effects (downloads, GPU memory), so it holds as little logic as possible: the decisions
/// live in <see cref="VariantChooser"/> and <see cref="VariantMemory"/>, which are tested without hardware.
/// </para>
/// </remarks>
public sealed class FoundryLocalBackend : IBackendSession
{
    /// <summary>
    /// The most tokens one request may use, prompt and answer together. The web service reserves the KV cache for
    /// prompt + max tokens, apparently rounded up to a power of two: up to 2,048 tokens Phi-4-mini stays inside a
    /// 4 GB GPU (measured ~30 tokens a second), at 2,076 it spills into shared memory (~3 tokens a second).
    /// </summary>
    public const int TokenBudget = 2048;

    /// <summary>Room for the test question's prompt and chat template inside <see cref="TokenBudget"/>.</summary>
    private const int WarmUpPromptTokens = 64;

    /// <summary>
    /// How long a running host may take to say whether a model is loaded. Generous: right after a failed load the
    /// host may still be busy freeing GPU memory, and a slow answer must not count as a crash.
    /// </summary>
    private static readonly TimeSpan HostAnswerTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long unloading a variant or closing the connection to the host may take before LogLens goes on.</summary>
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long the host may take to end: measured 5 to 6 seconds, longer when it still writes an answer.</summary>
    private static readonly TimeSpan HostExitTimeout = TimeSpan.FromSeconds(60);

    private const string HostProcessName = "foundry-local-host";

    private readonly FoundryLocalManager _manager;
    private readonly IReadOnlyCollection<int> _hosts;

    private FoundryLocalBackend(
        FoundryLocalManager manager, IReadOnlyCollection<int> hosts, VariantCandidate variant, IChatClient chatClient)
    {
        _manager = manager;
        _hosts = hosts;
        Variant = variant;
        ChatClient = chatClient;
    }

    /// <summary>The loaded model, for the rest of LogLens. Every request must fit in <see cref="TokenBudget"/>.</summary>
    public IChatClient ChatClient { get; }

    /// <summary>Which variant loaded: device and provider, for the CLI's and UI's "which model" line.</summary>
    public VariantCandidate Variant { get; }

    /// <summary>E.g. <c>Phi-4-mini-instruct-generic-gpu:5 on GPU (WebGPU)</c>.</summary>
    public string Description => $"{Variant.Id} on {Describe(Variant)}";

    /// <summary>
    /// Starts Foundry Local and loads the best variant of <see cref="FoundryLocalSettings.ModelAlias"/> this machine
    /// can run. The first start may download an execution provider and the model (gigabytes); later starts load
    /// the remembered variant from the cache.
    /// </summary>
    /// <remarks>
    /// One session at a time: a second call while another session is open keeps that one's host and its settings
    /// (AppName, AppDataDir, ModelCacheDir). After a session ended, or a start failed or was cancelled, the next call
    /// starts a new host.
    /// </remarks>
    /// <exception cref="FoundryLocalUnavailableException">
    /// No variant could be loaded, or Foundry's host crashed; the message says why for each variant tried.
    /// </exception>
    public static async Task<FoundryLocalBackend> StartAsync(
        FoundryLocalSettings settings, IProgress<BackendProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var startedBefore = FoundryLocalManager.IsInitialized;
        var otherHosts = HostIds();
        try
        {
            return await StartAsync(settings, startedBefore, otherHosts, progress, cancellationToken);
        }
        catch when (!startedBefore && FoundryLocalManager.IsInitialized)
        {
            // Failed or cancelled: the caller gets no session to dispose, so free what this start already loaded.
            Report(progress, "Stopping Foundry Local");
            await ReleaseAsync(FoundryLocalManager.Instance, [.. HostIds().Except(otherHosts)], HostExitTimeout);
            throw;
        }
    }

    private static async Task<FoundryLocalBackend> StartAsync(
        FoundryLocalSettings settings,
        bool startedBefore,
        IReadOnlyCollection<int> otherHosts,
        IProgress<BackendProgress>? progress,
        CancellationToken cancellationToken)
    {
        Report(progress, "Starting Foundry Local");
        if (!startedBefore)
        {
            var configuration = new Configuration
            {
                AppName = settings.AppName,
                AppDataDir = settings.AppDataDir,
                ModelCacheDir = settings.ModelCacheDir,
                UseSharedHost = true,
                Web = new Configuration.WebService { Urls = "http://127.0.0.1:0" }, // this machine only, any free port
            };
            await FoundryLocalManager.CreateAsync(configuration, NullLogger.Instance, cancellationToken);
        }

        var manager = FoundryLocalManager.Instance;

        Report(progress, "Reading the model catalog");

        // Translate the SDK's variants into LogLens's terms, keeping the SDK object for each to load it later.
        var sdkVariants = new Dictionary<string, IModel>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<VariantCandidate>();
        try
        {
            var catalog = await manager.GetCatalogAsync(cancellationToken);
            var model = await catalog.GetModelAsync(settings.ModelAlias, cancellationToken)
                ?? throw new FoundryLocalUnavailableException($"The Foundry Local catalog has no model '{settings.ModelAlias}'.");
            foreach (var variant in model.Variants)
            {
                var candidate = ToCandidate(variant, await variant.IsCachedAsync(cancellationToken));
                sdkVariants[candidate.Id] = variant;
                candidates.Add(candidate);
            }
        }
        catch (FoundryLocalException e)
        {
            throw new FoundryLocalUnavailableException($"Foundry Local could not read its model catalog: {e.Message}", e);
        }

        var providers = manager.DiscoverEps();
        var memory = new VariantMemory(settings.MemoryPath);
        var remembered = memory.Load();
        var plan = VariantChooser.Plan(
            candidates,
            providers.Select(ep => ep.Name),
            settings.RequestedVariantId,
            remembered.LastWorkingId,
            remembered.CrashedIds,
            NpuDetector.IsPresent(),
            settings.AllowCpu);

        // While another session is open, its host may have stopped: then every call fails, and that must not be blamed
        // on the first variant.
        if (startedBefore && plan.ToTry.Count > 0 && await HostStoppedAsync(sdkVariants[plan.ToTry[0].Id]))
        {
            throw new FoundryLocalUnavailableException(
                "Foundry Local's host is no longer running: it stopped earlier in this run. Stop the model, then start it again.");
        }

        string? address = null; // the web service starts once, after the first variant loads
        var failures = new List<(VariantCandidate Variant, string Reason)>();
        foreach (var candidate in plan.ToTry)
        {
            var variant = sdkVariants[candidate.Id];
            IChatClient chatClient;
            try
            {
                await RegisterProviderAsync(manager, providers, candidate, progress, cancellationToken);

                if (!candidate.IsCached)
                {
                    Report(progress, $"Downloading {candidate.Id} ({candidate.SizeMb:N0} MB)", 0);
                    await variant.DownloadAsync(percent => Report(progress, $"Downloading {candidate.Id}", percent), cancellationToken);
                }

                Report(progress, $"Loading {candidate.Id} on {Describe(candidate)}");
                await variant.LoadAsync(cancellationToken);
                address ??= await StartWebServiceAsync(manager, cancellationToken);
                chatClient = CreateChatClient(address, candidate.Id);

                Report(progress, $"Asking {candidate.Id} a test question");
                await WarmUpAsync(chatClient, cancellationToken);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                // Not cancelled by the caller: a failure of this variant. That includes the OpenAI client's timeout,
                // which arrives as a TaskCanceledException.
                failures.Add((candidate, e.Message));
                if (await HostStoppedAsync(variant))
                {
                    // Every later call would fail the same way: remember the crash and stop here.
                    var saved = memory.SaveCrashed(candidate.Id);
                    throw new FoundryLocalUnavailableException(HostCrashed(candidate, failures, saved ? null : memory.FilePath));
                }

                if (remembered.LastWorkingId is { } lastWorking && string.Equals(candidate.Id, lastWorking, StringComparison.OrdinalIgnoreCase))
                {
                    ReportUnsaved(memory.ForgetWorking(), memory, progress); // it no longer works: do not try it first next time
                }

                await UnloadQuietlyAsync(variant); // free its memory for the next variant, if it got that far
                continue;
            }

            ReportUnsaved(memory.SaveWorking(candidate.Id), memory, progress);
            Report(progress, $"Ready: {candidate.Id} on {Describe(candidate)}");
            return new FoundryLocalBackend(manager, [.. HostIds().Except(otherHosts)], candidate, chatClient);
        }

        throw new FoundryLocalUnavailableException(NothingLoaded(settings.ModelAlias, failures, plan.Skipped));
    }

    /// <summary>
    /// Leaves Foundry's host, which then ends by itself within seconds and frees the model's memory. Does not wait for
    /// that, and does not throw: when the host has already crashed, there is nothing left to stop.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        ChatClient.Dispose();
        await ReleaseAsync(_manager, _hosts, TimeSpan.Zero);
    }

    /// <inheritdoc/>
    public Task<bool> UnloadAsync()
    {
        ChatClient.Dispose();
        return ReleaseAsync(_manager, _hosts, HostExitTimeout);
    }

    /// <summary>
    /// Closes the connection to Foundry's host and waits up to <paramref name="patience"/> for the host to end, because
    /// only then the model's memory is free. A host that another program also uses goes on: that gives false.
    /// </summary>
    private static async Task<bool> ReleaseAsync(FoundryLocalManager manager, IReadOnlyCollection<int> hosts, TimeSpan patience)
    {
        try
        {
            await Task.Run(manager.Dispose).WaitAsync(CleanupTimeout);
        }
        catch (Exception e) when (e is FoundryLocalException or TimeoutException)
        {
        }

        return await EndedAsync(() => HostIds().Intersect(hosts).Any(), patience, TimeSpan.FromMilliseconds(100));
    }

    /// <summary>Waits until something no longer runs; false when it still does after <paramref name="patience"/>.</summary>
    internal static async Task<bool> EndedAsync(Func<bool> isRunning, TimeSpan patience, TimeSpan pause)
    {
        var clock = Stopwatch.StartNew();
        while (isRunning())
        {
            if (clock.Elapsed >= patience)
            {
                return false;
            }

            await Task.Delay(pause);
        }

        return true;
    }

    /// <summary>The Foundry hosts running now; those not there before a start belong to it.</summary>
    private static int[] HostIds()
    {
        var processes = Process.GetProcessesByName(HostProcessName);
        var ids = processes.Select(process => process.Id).ToArray();
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return ids;
    }

    /// <summary>Starts the host's web service and returns its address, e.g. <c>http://127.0.0.1:51735</c>.</summary>
    private static async Task<string> StartWebServiceAsync(FoundryLocalManager manager, CancellationToken cancellationToken)
    {
        await manager.StartWebServiceAsync(cancellationToken);
        return manager.Urls?.FirstOrDefault()?.TrimEnd('/')
            ?? throw new InvalidOperationException("Foundry Local's web service started without an address.");
    }

    /// <summary>
    /// Microsoft's OpenAI client, pointed at the local web service. The API key is required by the client but not
    /// checked by Foundry. No retries: a local service that refused once refuses again. A long timeout: a slow machine
    /// may need minutes for a full answer, and callers cancel with their token instead.
    /// </summary>
    private static IChatClient CreateChatClient(string address, string variantId)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri($"{address}/v1"),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
            NetworkTimeout = TimeSpan.FromMinutes(10),
        };
        return new OpenAIClient(new ApiKeyCredential("local"), options).GetChatClient(variantId).AsIChatClient();
    }

    /// <summary>
    /// One short question with a full <see cref="TokenBudget"/>: the KV cache is reserved for prompt + max tokens when
    /// a request starts, so a variant that cannot hold a real request fails here and not at the first explanation.
    /// The stop sequences end the answer after its first line, so the test costs a second, not a whole budget.
    /// </summary>
    private static Task WarmUpAsync(IChatClient chatClient, CancellationToken cancellationToken) =>
        chatClient.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "Reply with the single word OK.")],
            new ChatOptions { MaxOutputTokens = TokenBudget - WarmUpPromptTokens, Temperature = 0, StopSequences = ["\n", "."] },
            cancellationToken);

    /// <summary>
    /// Did Foundry's host end, or stop answering? Once it has ended, every SDK call fails at once with a
    /// <see cref="FoundryLocalException"/> (the pipe to the host is broken, Windows error 109); while it runs, this
    /// question is answered within <see cref="HostAnswerTimeout"/>. A host that does not answer (e.g. the machine is
    /// paging) counts as stopped: nothing more can be done with it.
    /// </summary>
    private static async Task<bool> HostStoppedAsync(IModel variant)
    {
        try
        {
            await variant.IsLoadedAsync().WaitAsync(HostAnswerTimeout);
            return false;
        }
        catch (Exception e) when (e is FoundryLocalException or TimeoutException)
        {
            return true;
        }
    }

    private static async Task UnloadQuietlyAsync(IModel variant)
    {
        try
        {
            if (await variant.IsLoadedAsync().WaitAsync(HostAnswerTimeout))
            {
                await variant.UnloadAsync().WaitAsync(CleanupTimeout);
            }
        }
        catch (Exception e) when (e is FoundryLocalException or TimeoutException)
        {
            // The host is gone (and the model's memory with it), or not answering: go on without waiting for it.
        }
    }

    /// <summary>
    /// Says so when <see cref="VariantMemory"/> could not write its file: starting still works, but the next start
    /// will not know what happened on this one.
    /// </summary>
    private static void ReportUnsaved(bool saved, VariantMemory memory, IProgress<BackendProgress>? progress)
    {
        if (!saved)
        {
            Report(progress, $"Could not write {memory.FilePath}: the next start will not know which variant worked here");
        }
    }

    /// <summary>
    /// Downloads and registers the provider a variant needs, unless it is built in (CPU) or already registered.
    /// Uses the name as DiscoverEps() writes it: the catalog spells some differently (WebGPU / WebGpu).
    /// </summary>
    private static async Task RegisterProviderAsync(
        FoundryLocalManager manager, IReadOnlyList<EpInfo> providers, VariantCandidate candidate,
        IProgress<BackendProgress>? progress, CancellationToken cancellationToken)
    {
        if (candidate.NeedsNoProvider)
        {
            return;
        }

        var provider = providers.FirstOrDefault(ep => candidate.UsesProvider(ep.Name));
        if (provider is null || provider.IsRegistered)
        {
            return; // not offered: only a requested variant gets here, and its load will say what is missing
        }

        Report(progress, $"Downloading {provider.Name}", 0);
        var result = await manager.DownloadAndRegisterEpsAsync(
            [provider.Name], (name, percent) => Report(progress, $"Downloading {name}", percent), cancellationToken);
        if (!result.Success)
        {
            throw new InvalidOperationException($"{provider.Name} could not be downloaded and registered: {result.Status}.");
        }
    }

    private static VariantCandidate ToCandidate(IModel variant, bool isCached) => new(
        variant.Id,
        ParseDevice(variant.Info.Runtime?.DeviceType.ToString()),
        variant.Info.Runtime?.ExecutionProvider ?? "",
        (int)(variant.Info.FileSizeMb ?? 0),
        isCached);

    private static void Report(IProgress<BackendProgress>? progress, string step, double? percent = null) =>
        progress?.Report(new BackendProgress(step, percent));

    // ---- Plain helpers the tests check directly. ----

    /// <summary>The catalog's device type ("GPU", "CPU", "NPU") as a <see cref="ComputeDevice"/>; anything else is Other.</summary>
    internal static ComputeDevice ParseDevice(string? deviceType) => deviceType?.Trim().ToUpperInvariant() switch
    {
        "CPU" => ComputeDevice.Cpu,
        "GPU" => ComputeDevice.Gpu,
        "NPU" => ComputeDevice.Npu,
        _ => ComputeDevice.Other,
    };

    /// <summary>"GPU (WebGPU)", "CPU", "NPU (QNN)": the device and the provider without "ExecutionProvider".</summary>
    public static string Describe(VariantCandidate variant)
    {
        var device = variant.Device == ComputeDevice.Other ? "unknown device" : variant.Device.ToString().ToUpperInvariant();
        if (variant.NeedsNoProvider)
        {
            return device;
        }

        var provider = variant.ExecutionProvider.EndsWith("ExecutionProvider", StringComparison.Ordinal)
            ? variant.ExecutionProvider[..^"ExecutionProvider".Length]
            : variant.ExecutionProvider;
        return $"{device} ({provider})";
    }

    /// <summary>One message that says, for every variant, why it is not running: what a user needs to fix it.</summary>
    internal static string NothingLoaded(
        string alias, IReadOnlyList<(VariantCandidate Variant, string Reason)> failures, IReadOnlyList<SkippedVariant> skipped)
    {
        var lines = new List<string> { $"No variant of '{alias}' could be loaded:" };
        lines.AddRange(failures.Select(f => $"  {f.Variant.Id}: failed: {f.Reason}"));
        lines.AddRange(skipped.Select(s => $"  {s.Variant.Id}: skipped: {s.Reason}"));
        if (failures.Count == 0 && skipped.Count == 0)
        {
            lines.Add("  the catalog lists no variants for it.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Says which variant crashed Foundry's host, what LogLens does about it, and how to try it again anyway. Earlier
    /// variants that failed without a crash are listed too.
    /// </summary>
    /// <param name="unsavedMemoryPath">The memory file when the crash could not be written to it; null when it was.</param>
    internal static string HostCrashed(
        VariantCandidate crashed, IReadOnlyList<(VariantCandidate Variant, string Reason)> failures, string? unsavedMemoryPath = null)
    {
        var lines = new List<string>
        {
            $"Foundry Local's host stopped while starting {crashed.Id} on {Describe(crashed)}.",
            unsavedMemoryPath is null
                ? "LogLens remembers this and tries other variants first on the next start."
                : $"LogLens could not write this to {unsavedMemoryPath}, so the next start may try this variant first again.",
            $"To try this one again, set {FoundryLocalSettings.ModelEnvironmentVariable}={crashed.Id}.",
        };
        lines.AddRange(failures.Select(f => $"  {f.Variant.Id}: failed: {f.Reason}"));
        return string.Join(Environment.NewLine, lines);
    }
}

/// <summary>What <see cref="FoundryLocalBackend"/> starts with; <see cref="FromEnvironment"/> gives the defaults.</summary>
/// <param name="ModelAlias">The catalog model, whose variants are tried: <c>phi-4-mini</c>.</param>
/// <param name="RequestedVariantId">A variant the user asked for (<c>LOGLENS_MODEL</c>, <c>--model</c>); null to choose.</param>
/// <param name="ModelCacheDir">Where models are stored; null for the SDK's default.</param>
/// <param name="MemoryPath">Where <see cref="VariantMemory"/> remembers working and crashed variants.</param>
/// <param name="AppDataDir">Where Foundry Local keeps its own files (providers, logs); null for the SDK's default.</param>
/// <param name="AllowCpu">Whether CPU variants are tried; the CLI sets it from <c>--cpu</c>. A requested one is tried either way.</param>
public sealed record FoundryLocalSettings(
    string ModelAlias,
    string? RequestedVariantId,
    string? ModelCacheDir,
    string MemoryPath,
    string? AppDataDir,
    string AppName = "LogLens",
    bool AllowCpu = true)
{
    public const string DefaultModelAlias = "phi-4-mini";
    public const string ModelEnvironmentVariable = "LOGLENS_MODEL";

    /// <summary>
    /// <c>%LOCALAPPDATA%\LogLens\foundry</c>, next to LogLens's own file, instead of the SDK's default
    /// <c>%USERPROFILE%\.LogLens</c>.
    /// </summary>
    public static string DefaultAppDataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogLens", "foundry");

    /// <summary>
    /// The defaults for this machine: <c>LOGLENS_MODEL</c> as the requested variant, and the Foundry CLI's model cache
    /// when it exists, so a model the CLI already downloaded is not downloaded again.
    /// </summary>
    public static FoundryLocalSettings FromEnvironment() => new(
        DefaultModelAlias,
        NullIfBlank(Environment.GetEnvironmentVariable(ModelEnvironmentVariable)),
        ExistingCliCache(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
        VariantMemory.DefaultPath,
        DefaultAppDataDir);

    /// <summary><c>~\.foundry\cache\models</c> when the Foundry CLI created it; null otherwise.</summary>
    internal static string? ExistingCliCache(string userProfile)
    {
        var path = Path.Combine(userProfile, ".foundry", "cache", "models");
        return Directory.Exists(path) ? path : null;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>One step of starting the backend, for a progress line or bar.</summary>
/// <param name="Step">What is happening, e.g. "Downloading WebGpuExecutionProvider".</param>
/// <param name="Percent">0 to 100 for downloads; null for steps without a measurable progress.</param>
public sealed record BackendProgress(string Step, double? Percent);

/// <summary>Foundry Local could not provide a model; the message lists why for each variant.</summary>
public sealed class FoundryLocalUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
