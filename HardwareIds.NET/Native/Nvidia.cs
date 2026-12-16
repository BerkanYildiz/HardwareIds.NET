namespace HardwareIds.NET.Native
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;

    internal sealed class NvidiaGpuInfo
    {
        /// <summary>
        /// Gets or sets the PCI domain (segment); <c>null</c> when only NVAPI reported the GPU, since it gives no domain.
        /// </summary>
        public uint? Domain { get; set; }

        /// <summary>
        /// Gets or sets the PCI bus number.
        /// </summary>
        public uint Bus { get; set; }

        /// <summary>
        /// Gets or sets the PCI device number; <c>null</c> when only NVAPI reported the GPU, since it gives no device number.
        /// </summary>
        public uint? Device { get; set; }

        /// <summary>
        /// Gets or sets the UUID ("GPU-" followed by a GUID), as NVML and nvidia-smi report it.
        /// </summary>
        public string? Uuid { get; set; }

        /// <summary>
        /// Gets or sets the board serial number stored in the InfoROM.
        /// </summary>
        public string? SerialNumber { get; set; }
    }

    /// <summary>
    /// Reads the identifiers of the NVIDIA GPUs from the libraries the NVIDIA driver installs: NVML (nvml.dll) for the UUID
    /// and the board serial number, and NVAPI (nvapi64.dll) for the board serial number when NVML reports none.
    /// Both are loaded from the system directory only, never from the application's.
    /// </summary>
    internal static unsafe class Nvidia
    {
        private const string NVIDIA_INSTANCE_ID_PREFIX = @"PCI\VEN_10DE&";

        private const int NVML_SUCCESS = 0;
        private const int NVML_DEVICE_UUID_V2_BUFFER_SIZE = 96;
        private const int NVML_DEVICE_SERIAL_BUFFER_SIZE = 30;
        private const int NVML_PCI_INFO_SIZE = 68;
        private const int NVML_PCI_INFO_DOMAIN_OFFSET = 16;
        private const int NVML_PCI_INFO_BUS_OFFSET = 20;
        private const int NVML_PCI_INFO_DEVICE_OFFSET = 24;

        private const int NVAPI_OK = 0;
        private const int NVAPI_MAX_PHYSICAL_GPUS = 64;
        private const uint NVAPI_INITIALIZE_ID = 0x0150E828;
        private const uint NVAPI_UNLOAD_ID = 0xD22BDD7E;
        private const uint NVAPI_ENUM_PHYSICAL_GPUS_ID = 0xE5AC921F;
        private const uint NVAPI_GPU_GET_BUS_ID_ID = 0x1BE0B8E5;
        private const uint NVAPI_GPU_GET_BOARD_INFO_ID = 0x22D54523;
        private const int NV_BOARD_INFO_SIZE = 4 + 16;
        private const uint NV_BOARD_INFO_VER1 = NV_BOARD_INFO_SIZE | (1 << 16);

        /// <summary>
        /// Determines whether a device instance identifier belongs to an NVIDIA PCI device.
        /// </summary>
        /// <param name="InInstanceId">The device instance identifier.</param>
        public static bool IsNvidiaInstanceId(string? InInstanceId)
        {
            return InInstanceId != null && InInstanceId.StartsWith(NVIDIA_INSTANCE_ID_PREFIX, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Gets the NVIDIA GPUs NVML and NVAPI report; empty when neither library is installed.
        /// </summary>
        public static List<NvidiaGpuInfo> GetGpus()
        {
            try
            {
                var Gpus = GetNvmlGpus();

                if (Gpus.Count == 0 || Gpus.Any(T => T.SerialNumber == null))
                    MergeBoardSerials(Gpus, GetNvapiBoardSerials());

                return Gpus;
            }
            catch
            {
                return [];
            }
        }

        /// <summary>
        /// Finds the GPU at the given PCI location; <c>null</c> when none, or more than one, matches.
        /// </summary>
        /// <param name="InGpus">The GPUs.</param>
        /// <param name="InBusNumber">The bus number of the device node: the PCI bus in its lower 8 bits, and the PCI segment, when Windows reports it, above them.</param>
        /// <param name="InDevice">The PCI device number.</param>
        public static NvidiaGpuInfo? FindGpu(List<NvidiaGpuInfo> InGpus, uint InBusNumber, uint InDevice)
        {
            var Bus = InBusNumber & 0xFF;
            var Segment = InBusNumber >> 8;
            var Matches = InGpus.Where(T => T.Bus == Bus && (T.Device == null || T.Device == InDevice) && (Segment == 0 || T.Domain == null || T.Domain == Segment)).ToList();
            return Matches.Count == 1 ? Matches[0] : null;
        }

        /// <summary>
        /// Adds the board serial numbers NVAPI reported to the GPUs NVML reported, matched by PCI bus: a GPU NVML did not
        /// report is added, and a bus shared by several GPUs is left alone.
        /// </summary>
        /// <param name="InGpus">The GPUs NVML reported.</param>
        /// <param name="InBoardSerials">The GPUs NVAPI reported, with their bus and board serial number.</param>
        public static void MergeBoardSerials(List<NvidiaGpuInfo> InGpus, List<NvidiaGpuInfo> InBoardSerials)
        {
            foreach (var BoardSerial in InBoardSerials)
            {
                var Candidates = InGpus.Where(T => T.Bus == BoardSerial.Bus).ToList();

                if (Candidates.Count == 0)
                    InGpus.Add(BoardSerial);
                else if (Candidates.Count == 1 && Candidates[0].SerialNumber == null)
                    Candidates[0].SerialNumber = BoardSerial.SerialNumber;
            }
        }

        /// <summary>
        /// Decodes a null-terminated ASCII string returned by NVML; <c>null</c> when it is empty.
        /// </summary>
        /// <param name="InBuffer">The buffer.</param>
        public static string? DecodeString(byte[] InBuffer)
        {
            var End = Array.IndexOf(InBuffer, (byte) 0);
            var Value = Encoding.ASCII.GetString(InBuffer, 0, End >= 0 ? End : InBuffer.Length).Trim(' ');
            return Value.Length > 0 ? Value : null;
        }

        /// <summary>
        /// Formats the BoardNum field of NV_BOARD_INFO: its text when it holds printable ASCII padded with null characters,
        /// otherwise its bytes in hexadecimal, and <c>null</c> when it is blank (all 0x00 or all 0xFF).
        /// </summary>
        /// <param name="InBoardNumber">The 16 bytes of the field.</param>
        public static string? FormatBoardSerial(byte[] InBoardNumber)
        {
            if (InBoardNumber.All(T => T == 0x00) || InBoardNumber.All(T => T == 0xFF))
                return null;

            var End = Array.IndexOf(InBoardNumber, (byte) 0);
            var Length = End >= 0 ? End : InBoardNumber.Length;

            if (Length > 0 && InBoardNumber.Take(Length).All(T => T >= 0x20 && T <= 0x7E) && InBoardNumber.Skip(Length).All(T => T == 0))
            {
                var Text = Encoding.ASCII.GetString(InBoardNumber, 0, Length).Trim(' ');

                if (Text.Length > 0)
                    return Text;
            }

            return Storage.FormatHex(InBoardNumber);
        }

        private static List<NvidiaGpuInfo> GetNvmlGpus()
        {
            var Result = new List<NvidiaGpuInfo>();
            var Module = Kernel32.LoadLibraryExW("nvml.dll", IntPtr.Zero, Kernel32.LOAD_LIBRARY_SEARCH_SYSTEM32);

            if (Module == IntPtr.Zero)
                return Result;

            var Unload = true;

            try
            {
                var Init = (delegate* unmanaged[Cdecl]<int>) (void*) Kernel32.GetProcAddress(Module, "nvmlInit_v2");
                var Shutdown = (delegate* unmanaged[Cdecl]<int>) (void*) Kernel32.GetProcAddress(Module, "nvmlShutdown");
                var GetCount = (delegate* unmanaged[Cdecl]<uint*, int>) (void*) Kernel32.GetProcAddress(Module, "nvmlDeviceGetCount_v2");
                var GetHandle = (delegate* unmanaged[Cdecl]<uint, IntPtr*, int>) (void*) Kernel32.GetProcAddress(Module, "nvmlDeviceGetHandleByIndex_v2");
                var GetPciInfo = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>) (void*) Kernel32.GetProcAddress(Module, "nvmlDeviceGetPciInfo_v3");
                var GetUuid = (delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int>) (void*) Kernel32.GetProcAddress(Module, "nvmlDeviceGetUUID");
                var GetSerial = (delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int>) (void*) Kernel32.GetProcAddress(Module, "nvmlDeviceGetSerial");

                if (Init == null || Shutdown == null || GetCount == null || GetHandle == null || GetPciInfo == null || GetUuid == null || GetSerial == null)
                    return Result;

                if (Init() != NVML_SUCCESS)
                    return Result;

                try
                {
                    uint Count = 0;

                    if (GetCount(&Count) != NVML_SUCCESS)
                        return Result;

                    for (uint I = 0; I < Count; I++)
                    {
                        IntPtr Device;

                        if (GetHandle(I, &Device) != NVML_SUCCESS)
                            continue;

                        var PciInfo = new byte[NVML_PCI_INFO_SIZE];
                        int Status;

                        fixed (byte* PciInfoPtr = PciInfo)
                            Status = GetPciInfo(Device, PciInfoPtr);

                        if (Status != NVML_SUCCESS)
                            continue;

                        Result.Add(new NvidiaGpuInfo
                        {
                            Domain = BitConverter.ToUInt32(PciInfo, NVML_PCI_INFO_DOMAIN_OFFSET),
                            Bus = BitConverter.ToUInt32(PciInfo, NVML_PCI_INFO_BUS_OFFSET),
                            Device = BitConverter.ToUInt32(PciInfo, NVML_PCI_INFO_DEVICE_OFFSET),
                            Uuid = ReadNvmlString(GetUuid, Device, NVML_DEVICE_UUID_V2_BUFFER_SIZE),
                            SerialNumber = ReadNvmlString(GetSerial, Device, NVML_DEVICE_SERIAL_BUFFER_SIZE),
                        });
                    }
                }
                finally
                {
                    Unload = Shutdown() == NVML_SUCCESS;
                }
            }
            finally
            {
                //
                // A library that refused to shut down may still run threads of its own: it stays loaded.
                //

                if (Unload)
                    Kernel32.FreeLibrary(Module);
            }

            return Result;
        }

        private static string? ReadNvmlString(delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int> InFunction, IntPtr InDevice, int InSize)
        {
            var Buffer = new byte[InSize];
            int Status;

            fixed (byte* BufferPtr = Buffer)
                Status = InFunction(InDevice, BufferPtr, (uint) InSize);

            return Status == NVML_SUCCESS ? DecodeString(Buffer) : null;
        }

        private static List<NvidiaGpuInfo> GetNvapiBoardSerials()
        {
            var Result = new List<NvidiaGpuInfo>();
            var Module = Kernel32.LoadLibraryExW(IntPtr.Size == 8 ? "nvapi64.dll" : "nvapi.dll", IntPtr.Zero, Kernel32.LOAD_LIBRARY_SEARCH_SYSTEM32);

            if (Module == IntPtr.Zero)
                return Result;

            var Unload = true;

            try
            {
                //
                // NVAPI exports a single function, which returns the others by their identifier (nvapi_interface.h of the NVAPI SDK).
                //

                var QueryInterface = (delegate* unmanaged[Cdecl]<uint, void*>) (void*) Kernel32.GetProcAddress(Module, "nvapi_QueryInterface");

                if (QueryInterface == null)
                    return Result;

                var Initialize = (delegate* unmanaged[Cdecl]<int>) QueryInterface(NVAPI_INITIALIZE_ID);
                var NvUnload = (delegate* unmanaged[Cdecl]<int>) QueryInterface(NVAPI_UNLOAD_ID);
                var EnumPhysicalGpus = (delegate* unmanaged[Cdecl]<IntPtr*, uint*, int>) QueryInterface(NVAPI_ENUM_PHYSICAL_GPUS_ID);
                var GetBusId = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>) QueryInterface(NVAPI_GPU_GET_BUS_ID_ID);
                var GetBoardInfo = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>) QueryInterface(NVAPI_GPU_GET_BOARD_INFO_ID);

                if (Initialize == null || NvUnload == null || EnumPhysicalGpus == null || GetBusId == null || GetBoardInfo == null)
                    return Result;

                if (Initialize() != NVAPI_OK)
                    return Result;

                try
                {
                    var Handles = new IntPtr[NVAPI_MAX_PHYSICAL_GPUS];
                    uint Count = 0;
                    int Status;

                    fixed (IntPtr* HandlesPtr = Handles)
                        Status = EnumPhysicalGpus(HandlesPtr, &Count);

                    if (Status != NVAPI_OK)
                        return Result;

                    for (var I = 0; I < Math.Min(Count, NVAPI_MAX_PHYSICAL_GPUS); I++)
                    {
                        uint Bus = 0;

                        if (GetBusId(Handles[I], &Bus) != NVAPI_OK)
                            continue;

                        var BoardInfo = new byte[NV_BOARD_INFO_SIZE];
                        BitConverter.GetBytes(NV_BOARD_INFO_VER1).CopyTo(BoardInfo, 0);

                        fixed (byte* BoardInfoPtr = BoardInfo)
                            Status = GetBoardInfo(Handles[I], BoardInfoPtr);

                        if (Status != NVAPI_OK)
                            continue;

                        var SerialNumber = FormatBoardSerial(BoardInfo.Skip(4).ToArray());

                        if (SerialNumber != null)
                            Result.Add(new NvidiaGpuInfo { Bus = Bus, SerialNumber = SerialNumber });
                    }
                }
                finally
                {
                    Unload = NvUnload() == NVAPI_OK;
                }
            }
            finally
            {
                if (Unload)
                    Kernel32.FreeLibrary(Module);
            }

            return Result;
        }
    }
}
