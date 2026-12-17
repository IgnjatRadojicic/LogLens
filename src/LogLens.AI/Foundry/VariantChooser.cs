namespace LogLens.AI.Foundry;

/// <summary>
/// Decides in which order to try a model's variants on this machine. It only decides: downloading and loading are
/// <c>FoundryLocalBackend</c>'s job, which goes down <see cref="VariantPlan.ToTry"/> until one loads.
/// </summary>
/// <remarks>
/// The rules, in order:
/// <list type="number">
/// <item>A variant the user asked for by id (<c>LOGLENS_MODEL</c>, <c>--model</c>) is the only one tried, even if
/// this machine does not seem to offer its provider: the user may know better, and the load error will say why.</item>
/// <item>Otherwise a variant is skipped when it needs a provider this machine does not offer (the CPU provider is
/// built in and always offered), or when it runs on an NPU and this machine has none: a provider such as OpenVINO
/// is offered on every Intel PC, but its NPU variant only fails after a 2 GB download. A CPU variant is skipped
/// too unless the caller allows it: it takes minutes per group, and skipping it here saves loading it for nothing.</item>
/// <item>The rest are sorted: variants that crashed Foundry's host on this machine last (a crash can be
/// temporary, e.g. another program held the GPU's memory, so they are still tried when nothing else works), the
/// variant that loaded last time first (it is proven here), then by chip (NPU, GPU, CPU), then WebGPU before other
/// GPU providers (it runs on every GPU vendor, while OpenVINO's "GPU" is Intel graphics and CUDA is NVIDIA only),
/// then already downloaded first, then the smaller download, then by id so the order never depends on the
/// catalog's order.</item>
/// </list>
/// </remarks>
public static class VariantChooser
{
    /// <summary>Why a CPU variant was skipped when CPU variants are not allowed.</summary>
    public const string CpuNotAllowed = "runs on the CPU, which takes minutes per group; CPU variants are tried only with --cpu";

    /// <summary>GPU providers tried before any other GPU provider, best first.</summary>
    public static readonly IReadOnlyList<string> PreferredGpuProviders = ["WebGPUExecutionProvider"];

    /// <param name="variants">The model's variants from the catalog.</param>
    /// <param name="offeredProviders">
    /// The providers this machine can use (<c>DiscoverEps()</c>), registered or not: registering is a download the
    /// backend does when it gets to a variant.
    /// </param>
    /// <param name="requestedId">A variant id the user asked for; null to choose automatically.</param>
    /// <param name="lastWorkingId">The variant that loaded last time on this machine; null when none did yet.</param>
    /// <param name="crashedIds">Variants that crashed Foundry's host on this machine; tried last.</param>
    /// <param name="hasNpu">Whether this machine has an NPU (<see cref="NpuDetector"/>); NPU variants are skipped when not.</param>
    /// <param name="allowCpu">Whether CPU variants may be tried (<c>--cpu</c>); a requested one is tried either way.</param>
    public static VariantPlan Plan(
        IEnumerable<VariantCandidate> variants,
        IEnumerable<string> offeredProviders,
        string? requestedId = null,
        string? lastWorkingId = null,
        IEnumerable<string>? crashedIds = null,
        bool hasNpu = true,
        bool allowCpu = true)
    {
        var all = variants.ToList();
        var skipped = new List<SkippedVariant>();

        if (requestedId is not null)
        {
            var requested = all.Where(v => SameId(v.Id, requestedId)).ToList();
            skipped.AddRange(all.Except(requested).Select(v => new SkippedVariant(v, $"not the requested variant {requestedId}")));
            return new VariantPlan(requested, skipped);
        }

        var offered = offeredProviders.ToList();
        var usable = new List<VariantCandidate>();
        foreach (var variant in all)
        {
            if (!variant.NeedsNoProvider && !offered.Any(variant.UsesProvider))
            {
                skipped.Add(new SkippedVariant(variant, $"needs {variant.ExecutionProvider}, which this machine does not offer"));
            }
            else if (variant.Device == ComputeDevice.Npu && !hasNpu)
            {
                skipped.Add(new SkippedVariant(variant, "runs on an NPU, and Windows reports none on this machine"));
            }
            else if (variant.Device == ComputeDevice.Cpu && !allowCpu)
            {
                skipped.Add(new SkippedVariant(variant, CpuNotAllowed));
            }
            else
            {
                usable.Add(variant);
            }
        }

        var crashed = crashedIds?.ToList() ?? [];
        var ordered = usable
            .OrderBy(v => crashed.Any(id => SameId(v.Id, id)))
            .ThenByDescending(v => lastWorkingId is not null && SameId(v.Id, lastWorkingId))
            .ThenBy(v => DeviceRank(v.Device))
            .ThenBy(ProviderRank)
            .ThenByDescending(v => v.IsCached)
            .ThenBy(v => v.SizeMb)
            .ThenBy(v => v.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new VariantPlan(ordered, skipped);
    }

    /// <summary>NPU first (built for this work, frees the GPU), then GPU, then CPU, then unknown chips.</summary>
    private static int DeviceRank(ComputeDevice device) => device switch
    {
        ComputeDevice.Npu => 0,
        ComputeDevice.Gpu => 1,
        ComputeDevice.Cpu => 2,
        _ => 3,
    };

    /// <summary>The position in <see cref="PreferredGpuProviders"/>; every other provider after them.</summary>
    private static int ProviderRank(VariantCandidate variant)
    {
        for (var i = 0; i < PreferredGpuProviders.Count; i++)
        {
            if (variant.UsesProvider(PreferredGpuProviders[i]))
            {
                return i;
            }
        }

        return PreferredGpuProviders.Count;
    }

    /// <summary>The catalog mixes case in ids (<c>Phi-4-mini-...</c>, <c>phi-4-mini-...</c>), so ids are compared ignoring it.</summary>
    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <param name="ToTry">Variants to try, best first. Empty when none can run here.</param>
/// <param name="Skipped">Variants left out, with the reason: shown when nothing could be loaded.</param>
public sealed record VariantPlan(IReadOnlyList<VariantCandidate> ToTry, IReadOnlyList<SkippedVariant> Skipped);

public sealed record SkippedVariant(VariantCandidate Variant, string Reason);
