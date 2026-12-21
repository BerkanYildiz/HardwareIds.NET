namespace HardwareIds.NET
{
    using System;
    using System.Linq;

    using global::HardwareIds.NET.Native;
    using global::HardwareIds.NET.Structures;
    using global::HardwareIds.NET.Structures.Components;

    public static partial class HardwareIds
    {
        internal static void RetrieveVideoControllers(Hwid InHwid)
        {
            try
            {
                var DisplayModes = User32.GetActiveDisplayModes();
                var InstanceIds = CfgMgr32.GetDeviceIds(CfgMgr32.GUID_DEVCLASS_DISPLAY);

                //
                // The NVIDIA libraries are only loaded when an NVIDIA adapter is present, since initializing NVML takes time.
                //

                var NvidiaGpus = InstanceIds.Any(Nvidia.IsNvidiaInstanceId) ? Nvidia.GetGpus() : [];

                foreach (var InstanceId in InstanceIds)
                {
                    var DevNode = CfgMgr32.LocateDevNode(InstanceId);

                    if (DevNode is null)
                        continue;

                    DisplayModes.TryGetValue(InstanceId, out var Mode);
                    NvidiaGpuInfo? Gpu = null;

                    if (Nvidia.IsNvidiaInstanceId(InstanceId)
                        && CfgMgr32.GetDevNodeUInt32Property(DevNode.Value, CfgMgr32.DEVPKEY_Device_BusNumber) is { } Bus
                        && CfgMgr32.GetDevNodeUInt32Property(DevNode.Value, CfgMgr32.DEVPKEY_Device_Address) is { } Address)
                    {
                        // For a PCI device, the address holds the device number in its upper 16 bits and the function number in its lower 16 bits.
                        // NVML numbers the bus within its PCI domain; FindGpu masks the segment out of the bus number.
                        Gpu = Nvidia.FindGpu(NvidiaGpus, Bus, Address >> 16);
                    }

                    InHwid.VideoControllers.Add(new HwVideo
                    {
                        Id = InHwid.VideoControllers.Count,
                        Name = CfgMgr32.GetDevNodeProperty(DevNode.Value, CfgMgr32.DEVPKEY_Device_DeviceDesc),
                        Width = Mode?.Width ?? 0,
                        Height = Mode?.Height ?? 0,
                        RefreshRate = Mode?.RefreshRate ?? 0,
                        DriverDate = GetDriverDate(CfgMgr32.GetDevNodeDateProperty(DevNode.Value, CfgMgr32.DEVPKEY_Device_DriverDate)) ?? default,
                        DriverVersion = CfgMgr32.GetDevNodeProperty(DevNode.Value, CfgMgr32.DEVPKEY_Device_DriverVersion),
                        InstanceId = InstanceId,
                        SerialNumber = Gpu?.SerialNumber,
                        Uuid = Gpu?.Uuid,
                    });
                }
            }
            catch (Exception)
            {
                // ...
            }
        }
    }
}
