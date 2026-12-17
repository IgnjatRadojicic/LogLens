using LogLens.AI.Foundry;

namespace LogLens.Tests.AI;

/// <summary>The variant choice on made-up machines, plus this PC exactly as its catalog and DiscoverEps() report it.</summary>
public class VariantChooserTests
{
    // This PC (RTX 3050 + Intel graphics, no NPU), copied from the catalog on 2026-12-15.
    private static readonly VariantCandidate OpenVinoGpu = new("phi-4-mini-instruct-openvino-gpu:2", ComputeDevice.Gpu, "OpenVINOExecutionProvider", 2205, IsCached: true);
    private static readonly VariantCandidate WebGpu = new("Phi-4-mini-instruct-generic-gpu:5", ComputeDevice.Gpu, "WebGPUExecutionProvider", 3809, IsCached: true);
    private static readonly VariantCandidate Cpu = new("Phi-4-mini-instruct-generic-cpu:5", ComputeDevice.Cpu, "CPUExecutionProvider", 4915, IsCached: false);
    private static readonly VariantCandidate[] ThisPcVariants = [OpenVinoGpu, WebGpu, Cpu];

    // DiscoverEps() on this PC: note "WebGpu", where the catalog writes "WebGPU".
    private static readonly string[] ThisPcProviders =
        ["OpenVINOExecutionProvider", "NvTensorRTRTXExecutionProvider", "CUDAExecutionProvider", "WebGpuExecutionProvider"];

    private static IEnumerable<string> Ids(VariantPlan plan) => plan.ToTry.Select(v => v.Id);

    [Fact]
    public void This_pc_tries_webgpu_then_openvino_then_cpu()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders);

        Assert.Equal([WebGpu.Id, OpenVinoGpu.Id, Cpu.Id], Ids(plan));
        Assert.Empty(plan.Skipped);
    }

    [Fact]
    public void The_variant_that_loaded_last_time_comes_first()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, lastWorkingId: "PHI-4-MINI-INSTRUCT-GENERIC-CPU:5");

        Assert.Equal([Cpu.Id, WebGpu.Id, OpenVinoGpu.Id], Ids(plan));
    }

    [Fact]
    public void A_last_working_variant_the_catalog_no_longer_has_changes_nothing()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, lastWorkingId: "phi-4-mini-instruct-generic-gpu:4");

        Assert.Equal([WebGpu.Id, OpenVinoGpu.Id, Cpu.Id], Ids(plan));
    }

    [Fact]
    public void A_variant_that_crashed_the_host_is_tried_last_even_after_the_cpu()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, crashedIds: ["PHI-4-MINI-INSTRUCT-GENERIC-GPU:5"]);

        Assert.Equal([OpenVinoGpu.Id, Cpu.Id, WebGpu.Id], Ids(plan));
        Assert.Empty(plan.Skipped);
    }

    [Fact]
    public void A_crash_outranks_having_worked_last_time()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, lastWorkingId: WebGpu.Id, crashedIds: [WebGpu.Id, OpenVinoGpu.Id]);

        Assert.Equal([Cpu.Id, WebGpu.Id, OpenVinoGpu.Id], Ids(plan));
    }

    [Fact]
    public void A_requested_variant_is_tried_even_when_it_crashed_before()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, requestedId: WebGpu.Id, crashedIds: [WebGpu.Id]);

        Assert.Equal([WebGpu.Id], Ids(plan));
    }

    [Fact]
    public void A_requested_variant_is_the_only_one_tried()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, requestedId: "phi-4-mini-instruct-openvino-gpu:2", lastWorkingId: WebGpu.Id);

        Assert.Equal([OpenVinoGpu.Id], Ids(plan));
        Assert.Equal(2, plan.Skipped.Count);
        Assert.All(plan.Skipped, s => Assert.StartsWith("not the requested variant", s.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void A_requested_variant_is_tried_even_when_its_provider_seems_missing()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, offeredProviders: [], requestedId: OpenVinoGpu.Id);

        Assert.Equal([OpenVinoGpu.Id], Ids(plan));
    }

    [Fact]
    public void An_unknown_requested_variant_leaves_nothing_to_try()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, requestedId: "phi-4-mini-instruct-cuda-gpu:1");

        Assert.Empty(plan.ToTry);
        Assert.Equal(3, plan.Skipped.Count);
    }

    [Fact]
    public void Without_gpu_providers_only_the_cpu_variant_is_left()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, offeredProviders: []);

        Assert.Equal([Cpu.Id], Ids(plan));
        Assert.Equal(
            ["needs OpenVINOExecutionProvider, which this machine does not offer", "needs WebGPUExecutionProvider, which this machine does not offer"],
            plan.Skipped.Select(s => s.Reason));
    }

    [Fact]
    public void Without_allow_cpu_the_cpu_variant_is_skipped_before_loading()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, allowCpu: false);

        Assert.Equal([WebGpu.Id, OpenVinoGpu.Id], Ids(plan));
        var skipped = Assert.Single(plan.Skipped);
        Assert.Equal(Cpu, skipped.Variant);
        Assert.Equal(VariantChooser.CpuNotAllowed, skipped.Reason);
    }

    [Fact]
    public void Without_allow_cpu_a_cpu_variant_that_worked_last_time_is_still_skipped()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, lastWorkingId: Cpu.Id, allowCpu: false);

        Assert.Equal([WebGpu.Id, OpenVinoGpu.Id], Ids(plan));
    }

    [Fact]
    public void Without_allow_cpu_and_without_gpu_providers_nothing_is_left_to_try()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, offeredProviders: [], allowCpu: false);

        Assert.Empty(plan.ToTry);
        Assert.Contains(plan.Skipped, s => s.Variant == Cpu && s.Reason == VariantChooser.CpuNotAllowed);
    }

    [Fact]
    public void A_requested_cpu_variant_is_tried_without_allow_cpu()
    {
        var plan = VariantChooser.Plan(ThisPcVariants, ThisPcProviders, requestedId: Cpu.Id, allowCpu: false);

        Assert.Equal([Cpu.Id], Ids(plan));
    }

    [Fact]
    public void A_copilot_plus_pc_tries_its_npu_first()
    {
        var npu = new VariantCandidate("phi-4-mini-instruct-qnn-npu:1", ComputeDevice.Npu, "QNNExecutionProvider", 2600, IsCached: false);

        var plan = VariantChooser.Plan([Cpu, npu, WebGpu], ["QNNExecutionProvider", "WebGpuExecutionProvider"]);

        Assert.Equal([npu.Id, WebGpu.Id, Cpu.Id], Ids(plan));
    }

    [Fact]
    public void An_intel_pc_without_an_npu_skips_openvinos_npu_variant()
    {
        // This PC: OpenVINO is offered (Intel CPU), but there is no NPU.
        var openVinoNpu = new VariantCandidate("phi-4-mini-instruct-openvino-npu:4", ComputeDevice.Npu, "OpenVINOExecutionProvider", 2205, IsCached: false);

        var plan = VariantChooser.Plan([.. ThisPcVariants, openVinoNpu], ThisPcProviders, hasNpu: false);

        Assert.Equal([WebGpu.Id, OpenVinoGpu.Id, Cpu.Id], Ids(plan));
        var skipped = Assert.Single(plan.Skipped);
        Assert.Equal(openVinoNpu, skipped.Variant);
        Assert.Equal("runs on an NPU, and Windows reports none on this machine", skipped.Reason);
    }

    [Fact]
    public void A_requested_npu_variant_is_tried_even_without_an_npu()
    {
        var npu = new VariantCandidate("phi-4-mini-instruct-qnn-npu:1", ComputeDevice.Npu, "QNNExecutionProvider", 2600, IsCached: false);

        var plan = VariantChooser.Plan([npu, WebGpu], ["WebGpuExecutionProvider"], requestedId: npu.Id, hasNpu: false);

        Assert.Equal([npu.Id], Ids(plan));
    }

    [Fact]
    public void Webgpu_wins_over_another_gpu_provider_even_when_that_one_is_downloaded()
    {
        var notDownloadedWebGpu = WebGpu with { IsCached = false };

        var plan = VariantChooser.Plan([OpenVinoGpu, notDownloadedWebGpu], ThisPcProviders);

        Assert.Equal([WebGpu.Id, OpenVinoGpu.Id], Ids(plan));
    }

    [Fact]
    public void Among_other_gpu_providers_the_downloaded_one_and_then_the_smaller_one_win()
    {
        var cuda = new VariantCandidate("phi-4-mini-instruct-cuda-gpu:1", ComputeDevice.Gpu, "CUDAExecutionProvider", 3000, IsCached: false);
        var tensorRt = new VariantCandidate("phi-4-mini-instruct-trtrtx-gpu:1", ComputeDevice.Gpu, "NvTensorRTRTXExecutionProvider", 3500, IsCached: true);
        var bigCuda = cuda with { Id = "phi-4-mini-instruct-cuda-gpu:2", SizeMb = 3200 };

        var plan = VariantChooser.Plan([bigCuda, cuda, tensorRt], ThisPcProviders);

        Assert.Equal([tensorRt.Id, cuda.Id, bigCuda.Id], Ids(plan));
    }

    [Fact]
    public void An_unknown_chip_is_tried_after_the_cpu()
    {
        var other = new VariantCandidate("phi-4-mini-instruct-future-xpu:1", ComputeDevice.Other, "FutureExecutionProvider", 1000, IsCached: true);

        var plan = VariantChooser.Plan([other, Cpu], ["FutureExecutionProvider"]);

        Assert.Equal([Cpu.Id, other.Id], Ids(plan));
    }

    [Fact]
    public void The_order_does_not_depend_on_the_catalogs_order()
    {
        var forwards = VariantChooser.Plan(ThisPcVariants, ThisPcProviders);
        var backwards = VariantChooser.Plan(ThisPcVariants.Reverse(), ThisPcProviders.Reverse());

        Assert.Equal(Ids(forwards), Ids(backwards));
    }

    [Theory]
    [InlineData("WebGpuExecutionProvider", true)]
    [InlineData("WEBGPUEXECUTIONPROVIDER", true)]
    [InlineData("WebGPU", false)]
    public void Provider_names_match_ignoring_case_but_not_partially(string name, bool matches) =>
        Assert.Equal(matches, WebGpu.UsesProvider(name));
}
