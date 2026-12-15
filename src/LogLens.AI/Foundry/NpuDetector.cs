using System.Runtime.InteropServices;

namespace LogLens.AI.Foundry;

/// <summary>
/// Tells whether this machine has an NPU, before any NPU variant is downloaded. Execution providers do not say it:
/// OpenVINO is offered on every Intel PC, NPU or not, and its NPU variant fails only after a 2 GB download.
/// </summary>
/// <remarks>
/// Windows puts every NPU (Intel AI Boost, AMD Ryzen AI, Qualcomm Hexagon) in the device class "Neural processors",
/// internally ComputeAccelerator. The question asked is: is a device of that class present right now? It goes
/// through Windows' Configuration Manager (<c>cfgmgr32.dll</c>), the same device list Device Manager shows.
/// </remarks>
internal static class NpuDetector
{
    /// <summary>The ComputeAccelerator device class.</summary>
    internal static readonly Guid ComputeAcceleratorClass = new("f01a9d53-3ff6-48d2-9f97-c8a7004be10c");

    /// <summary>
    /// True when Windows lists an NPU, and also when it cannot tell (another OS, a failed query): then NPU variants
    /// are tried as before, and a wrong guess costs a failed load instead of a missed NPU.
    /// </summary>
    public static bool IsPresent() => HasPresentDevice(ComputeAcceleratorClass) ?? true;

    /// <summary>Whether a device of <paramref name="deviceClass"/> is present; null when Windows cannot be asked.</summary>
    internal static bool? HasPresentDevice(Guid deviceClass)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            // The size, in characters, of the list of device ids in that class: one id per device, each ending
            // with \0, and one more \0 at the end. So a list of 1 character is empty.
            var result = CM_Get_Device_ID_List_Size(
                out var length, deviceClass.ToString("B"), CmGetIdListFilterClass | CmGetIdListFilterPresent);
            return result == CrSuccess ? length > 1 : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private const uint CrSuccess = 0;
    private const uint CmGetIdListFilterPresent = 0x00000100; // only devices that are there now, not remembered ones
    private const uint CmGetIdListFilterClass = 0x00000200;   // the filter is a device class GUID

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_List_SizeW")]
    private static extern uint CM_Get_Device_ID_List_Size(out uint length, string filter, uint flags);
}
