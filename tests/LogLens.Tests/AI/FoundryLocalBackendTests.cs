using LogLens.AI.Foundry;

namespace LogLens.Tests.AI;

/// <summary>
/// The parts of the backend that need no Foundry runtime: device names, the "which model" text, the message when
/// nothing loads, and the settings' defaults. Loading itself is checked on real hardware.
/// </summary>
public class FoundryLocalBackendTests
{
    private static readonly VariantCandidate WebGpu = new("Phi-4-mini-instruct-generic-gpu:5", ComputeDevice.Gpu, "WebGPUExecutionProvider", 3809, IsCached: true);
    private static readonly VariantCandidate OpenVino = new("phi-4-mini-instruct-openvino-gpu:2", ComputeDevice.Gpu, "OpenVINOExecutionProvider", 2205, IsCached: true);
    private static readonly VariantCandidate Cpu = new("Phi-4-mini-instruct-generic-cpu:5", ComputeDevice.Cpu, "CPUExecutionProvider", 4915, IsCached: false);

    [Theory]
    [InlineData("GPU", ComputeDevice.Gpu)]
    [InlineData("cpu", ComputeDevice.Cpu)]
    [InlineData(" NPU ", ComputeDevice.Npu)]
    [InlineData("FPGA", ComputeDevice.Other)]
    [InlineData(null, ComputeDevice.Other)]
    public void Catalog_device_types_become_compute_devices(string? deviceType, ComputeDevice expected) =>
        Assert.Equal(expected, FoundryLocalBackend.ParseDevice(deviceType));

    [Fact]
    public void A_variant_is_described_by_device_and_provider()
    {
        Assert.Equal("GPU (WebGPU)", FoundryLocalBackend.Describe(WebGpu));
        Assert.Equal("CPU", FoundryLocalBackend.Describe(Cpu));
        Assert.Equal("unknown device (Future)", FoundryLocalBackend.Describe(new VariantCandidate("x:1", ComputeDevice.Other, "Future", 1, false)));
    }

    [Fact]
    public void When_nothing_loads_the_message_says_why_for_every_variant()
    {
        var message = FoundryLocalBackend.NothingLoaded(
            "phi-4-mini",
            [(WebGpu, "WebGpuExecutionProvider could not be downloaded and registered: NetworkError."), (OpenVino, "OrtEpApi_ReleaseEpContextConfig_SinceV28")],
            [new SkippedVariant(Cpu, "not the requested variant x")]);

        Assert.Equal(
            [
                "No variant of 'phi-4-mini' could be loaded:",
                "  Phi-4-mini-instruct-generic-gpu:5: failed: WebGpuExecutionProvider could not be downloaded and registered: NetworkError.",
                "  phi-4-mini-instruct-openvino-gpu:2: failed: OrtEpApi_ReleaseEpContextConfig_SinceV28",
                "  Phi-4-mini-instruct-generic-cpu:5: skipped: not the requested variant x",
            ],
            message.Split(Environment.NewLine));
    }

    [Fact]
    public void A_model_without_variants_is_said_so() =>
        Assert.EndsWith("the catalog lists no variants for it.", FoundryLocalBackend.NothingLoaded("phi-4-mini", [], []), StringComparison.Ordinal);

    [Fact]
    public void The_cli_cache_is_used_only_when_it_exists()
    {
        var home = Path.Combine(Path.GetTempPath(), "loglens-tests", Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Null(FoundryLocalSettings.ExistingCliCache(home));

            var cache = Directory.CreateDirectory(Path.Combine(home, ".foundry", "cache", "models")).FullName;
            Assert.Equal(cache, FoundryLocalSettings.ExistingCliCache(home));
        }
        finally
        {
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [Fact]
    public void The_defaults_choose_phi_4_mini_and_keep_files_in_local_app_data()
    {
        var settings = FoundryLocalSettings.FromEnvironment();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.Equal("phi-4-mini", settings.ModelAlias);
        Assert.Equal(VariantMemory.DefaultPath, settings.MemoryPath);
        Assert.Equal(Path.Combine(localAppData, "LogLens", "foundry"), settings.AppDataDir);
        Assert.Equal("LogLens", settings.AppName);
    }

    [Fact]
    public void A_host_crash_names_the_variant_what_happens_next_and_how_to_retry_it()
    {
        var crashed = new VariantCandidate("Phi-4-mini-instruct-generic-gpu:5", ComputeDevice.Gpu, "WebGPUExecutionProvider", 3809, IsCached: true);
        var earlier = new VariantCandidate("phi-4-mini-instruct-qnn-npu:1", ComputeDevice.Npu, "QNNExecutionProvider", 2800, IsCached: true);

        var message = FoundryLocalBackend.HostCrashed(crashed, [(earlier, "model not supported"), (crashed, "pipe broken")]);

        Assert.Equal(
            [
                "Foundry Local's host stopped while starting Phi-4-mini-instruct-generic-gpu:5 on GPU (WebGPU).",
                "LogLens remembers this and tries other variants first on the next start.",
                "To try this one again, set LOGLENS_MODEL=Phi-4-mini-instruct-generic-gpu:5.",
                "  phi-4-mini-instruct-qnn-npu:1: failed: model not supported",
                "  Phi-4-mini-instruct-generic-gpu:5: failed: pipe broken",
            ],
            message.Split(Environment.NewLine));
    }

    [Fact]
    public void A_host_crash_that_could_not_be_remembered_says_so()
    {
        var crashed = new VariantCandidate("Phi-4-mini-instruct-generic-gpu:5", ComputeDevice.Gpu, "WebGPUExecutionProvider", 3809, IsCached: true);

        var message = FoundryLocalBackend.HostCrashed(crashed, [(crashed, "pipe broken")], @"C:\Users\x\AppData\Local\LogLens\foundry.json");

        Assert.Equal(
            @"LogLens could not write this to C:\Users\x\AppData\Local\LogLens\foundry.json, so the next start may try this variant first again.",
            message.Split(Environment.NewLine)[1]);
    }

    [Fact]
    public async Task Memory_counts_as_free_once_the_host_has_ended()
    {
        var checks = 0;

        Assert.True(await FoundryLocalBackend.EndedAsync(() => ++checks < 4, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(1)));
        Assert.Equal(4, checks);
    }

    [Fact]
    public async Task A_host_that_keeps_running_is_reported_as_not_freed() =>
        Assert.False(await FoundryLocalBackend.EndedAsync(() => true, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(1)));

    [Fact]
    public async Task Closing_LogLens_does_not_wait_for_the_host()
    {
        var checks = 0;

        Assert.False(await FoundryLocalBackend.EndedAsync(() => ++checks > 0, TimeSpan.Zero, TimeSpan.FromMinutes(5)));
        Assert.Equal(1, checks);
    }
}
