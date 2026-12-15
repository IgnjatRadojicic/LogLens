using LogLens.AI.Foundry;

namespace LogLens.Tests.AI;

/// <summary>
/// Asks Windows about device classes that every Windows PC has, or that no PC has, so the answers do not depend on
/// whether the test machine has an NPU.
/// </summary>
public sealed class NpuDetectorTests
{
    /// <summary>The Display adapters class: Windows always has at least its Basic Display Adapter.</summary>
    private static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");

    [Fact]
    public void A_class_with_a_present_device_is_found()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the device list is a Windows question
        }

        Assert.True(NpuDetector.HasPresentDevice(DisplayClass));
    }

    [Fact]
    public void A_class_without_devices_is_empty()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the device list is a Windows question
        }

        Assert.False(NpuDetector.HasPresentDevice(Guid.NewGuid()));
    }
}
