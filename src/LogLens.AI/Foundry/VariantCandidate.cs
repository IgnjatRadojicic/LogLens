namespace LogLens.AI.Foundry;

/// <summary>
/// One way to run a model on this machine: a variant from the Foundry Local catalog, described in LogLens's own
/// terms so the choosing logic (<see cref="VariantChooser"/>) never touches the SDK's types and can be tested with
/// made-up machines.
/// </summary>
/// <param name="Id">The variant's catalog id, e.g. <c>Phi-4-mini-instruct-generic-gpu:5</c>.</param>
/// <param name="Device">The kind of chip it runs on.</param>
/// <param name="ExecutionProvider">
/// The ONNX Runtime plug-in it needs, as the catalog writes it, e.g. <c>WebGPUExecutionProvider</c>.
/// </param>
/// <param name="SizeMb">Download size in megabytes, from the catalog.</param>
/// <param name="IsCached">True when its files are already on disk, so choosing it needs no model download.</param>
public sealed record VariantCandidate(string Id, ComputeDevice Device, string ExecutionProvider, int SizeMb, bool IsCached)
{
    /// <summary>The provider that ships inside ONNX Runtime: it never needs a download or registration.</summary>
    public const string CpuProvider = "CPUExecutionProvider";

    /// <summary>
    /// True when this variant runs on <paramref name="providerName"/>. Ignores case on purpose: the catalog writes
    /// <c>WebGPUExecutionProvider</c> while <c>DiscoverEps()</c> reports <c>WebGpuExecutionProvider</c>.
    /// </summary>
    public bool UsesProvider(string providerName) =>
        string.Equals(ExecutionProvider, providerName, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for the CPU variant, which runs without any provider download.</summary>
    public bool NeedsNoProvider => UsesProvider(CpuProvider);
}

/// <summary>The kind of chip a variant runs on, from the catalog's <c>DeviceType</c> (<c>CPU</c>, <c>GPU</c>, <c>NPU</c>).</summary>
public enum ComputeDevice
{
    /// <summary>A device type this version of LogLens does not know; tried last.</summary>
    Other,
    Cpu,
    Gpu,
    Npu,
}
