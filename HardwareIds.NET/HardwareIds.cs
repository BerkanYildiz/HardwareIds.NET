namespace HardwareIds.NET
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Reflection;
    using System.Threading;
    using System.Threading.Tasks;

    using global::HardwareIds.NET.Native;
    using global::HardwareIds.NET.Structures;

    public static partial class HardwareIds
    {
        /// <summary>
        /// Gets the version of the library ("2.4.0"), the one every snapshot carries in <see cref="Hwid.LibraryVersion"/>.
        /// </summary>
        public static string Version { get; } = ReadVersion();

        /// <summary>
        /// Gets the current hardware information of this (local) computer.
        /// The collectors run on the thread pool, so awaiting the scan never blocks the calling thread.
        /// </summary>
        /// <param name="InConfig">The configuration.</param>
        /// <param name="InCancellationToken">The cancellation token.</param>
    #if NET
        public static async ValueTask<Hwid> GetHwidAsync(HardwareIdsConfig? InConfig = null, CancellationToken InCancellationToken = default)
    #else
        public static async Task<Hwid> GetHwidAsync(HardwareIdsConfig? InConfig = null, CancellationToken InCancellationToken = default)
    #endif
        {
            var Hwid = new Hwid();
            var Config = InConfig ?? new HardwareIdsConfig();

            //
            // The collectors are blocking Windows calls, and the TPM alone can take hundreds of milliseconds:
            // they run on the thread pool, so that awaiting the scan never blocks the caller (a UI thread, for example).
            //

            var HwidTasks = await Task.Run(() => RunCollectors(Hwid, Config, InCancellationToken)).ConfigureAwait(false);
            await WaitForScansAsync(HwidTasks, InCancellationToken).ConfigureAwait(false);

            return Hwid;
        }

        /// <summary>
        /// Gets the current hardware information of this (local) computer.
        /// </summary>
        /// <param name="InConfig">The configuration.</param>
        /// <param name="InCancellationToken">The cancellation token.</param>
        public static Hwid GetHwid(HardwareIdsConfig? InConfig = null, CancellationToken InCancellationToken = default)
        {
            var Hwid = new Hwid();
            var HwidTasks = RunCollectors(Hwid, InConfig ?? new HardwareIdsConfig(), InCancellationToken);

            if (HwidTasks.Count > 0)
                WaitForScansAsync(HwidTasks, InCancellationToken).GetAwaiter().GetResult();

            return Hwid;
        }

        /// <summary>
        /// Starts the network scans the configuration asks for, then runs every collector on the calling thread.
        /// </summary>
        /// <returns>The network scans, which may still be running.</returns>
        private static List<Task> RunCollectors(Hwid InHwid, HardwareIdsConfig InConfig, CancellationToken InCancellationToken)
        {
            var HwidTasks = new List<Task>();

            // 
            // Read the SMBIOS table once; the baseboard, system, BIOS, processor and memory collectors are all built from it.
            // 

            SmbiosTable? Smbios = null;

            try
            {
                Smbios = SmbiosTable.Read();
            }
            catch
            {
                // ...
            }

            // 
            // Retrieve the WI-FI endpoints currently available around the computer.
            // 

            if (!InCancellationToken.IsCancellationRequested && InConfig.ScanNeighborEndpoints.GetValueOrDefault(false))
                HwidTasks.Add(ScanNetworkEndpointsAsync(InHwid, InConfig.DurationOfNetworkScan, InCancellationToken));

            // 
            // Retrieve information about the routers.
            // 

            if (!InCancellationToken.IsCancellationRequested && InConfig.ScanLocalNetworkDevices.GetValueOrDefault(false))
                HwidTasks.Add(Task.Run(() => ScanNetworkDevices(InHwid, InConfig.DurationOfLocalNetworkScan, InCancellationToken), InCancellationToken));

            // 
            // Retrieve the WI-FI endpoints this computer has connected to in the past.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveNetworkSignatures(InHwid);

            // 
            // Retrieve the disk devices connected to this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveDiskDrives(InHwid);

            // 
            // Retrieve the volumes configured on each disk plugged into this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveDiskVolumes(InHwid);

            // 
            // Retrieve the network adapters installed (and enabled) on this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveNetworkAdapters(InHwid);

            // 
            // Retrieve the Bluetooth radios installed on this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveBluetoothRadios(InHwid);

            // 
            // Retrieve the baseboard(s) installed on this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveBaseBoards(InHwid, Smbios);

            // 
            // Retrieve the motherboard(s) installed on this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveMotherBoards(InHwid, Smbios);

            // 
            // Retrieve the chassis (enclosures) of this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveChassis(InHwid, Smbios);

            // 
            // Retrieve the BIOS firmwares installed on this computer's motherboard(s).
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveFirmwares(InHwid, Smbios);

            // 
            // Retrieve the SMBIOS Table(s) configured on this computer's motherboard's bios(es).
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveSmbiosTables(InHwid, Smbios);

            // 
            // Retrieve the processor(s) installed on this computer's motherboard(s).
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveProcessors(InHwid, Smbios);

            // 
            // Retrieve the memory sticks installed on this computer's motherboard(s).
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveMemorySticks(InHwid, Smbios);

            // 
            // Retrieve the batteries present in this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveBatteries(InHwid);

            // 
            // Retrieve the monitors plugged into this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveMonitors(InHwid);

            // 
            // Retrieve the video controllers plugged into this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveVideoControllers(InHwid);

            // 
            // Retrieve the printers ever connected to this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrievePrinters(InHwid);

            // 
            // Retrieve the users that have ever logged into this computer.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveUserAccounts(InHwid);

            // 
            // Retrieve the operating systems' configuration.
            // 

            if (!InCancellationToken.IsCancellationRequested)
                RetrieveOperatingSystems(InHwid);

            //
            // Retrieve the TPM capabilities and, unless the configuration leaves them out, its public keys and certificates.
            //

            if (!InCancellationToken.IsCancellationRequested && InConfig.ScanTpm.GetValueOrDefault(true))
                RetrieveTpms(InHwid, InConfig.ScanTpmKeys.GetValueOrDefault(true), InCancellationToken);

            return HwidTasks;
        }

        /// <summary>
        /// Waits for every running network scan to terminate. A cancellation ends the wait, and never throws.
        /// </summary>
        private static async Task WaitForScansAsync(List<Task> InTasks, CancellationToken InCancellationToken)
        {
            try
            {
                await Task.WhenAll(InTasks)
                          #if NET
                          .WaitAsync(cancellationToken: InCancellationToken)
                          #endif
                          .ConfigureAwait(false);
            }
            catch
            {
                // ...
            }
        }

        /// <summary>
        /// Reads the package version of the assembly: its informational version, without the commit SourceLink appends to it ("2.4.0+1a2b3c").
        /// </summary>
        private static string ReadVersion()
        {
            var Assembly = typeof(HardwareIds).Assembly;
            var Informational = Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

            if (Informational is null || Informational.Length == 0)
                return Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

            var Build = Informational.IndexOf('+');
            return Build < 0 ? Informational : Informational.Substring(0, Build);
        }

        /// <summary>
        /// Gets the calendar date of a driver. Windows stores it as midnight UTC, which is the day before in the local time of the Americas.
        /// </summary>
        /// <param name="InDate">The driver date, in local time.</param>
        internal static DateTime? GetDriverDate(DateTime? InDate)
        {
            return InDate != null ? DateTime.SpecifyKind(InDate.Value.ToUniversalTime(), DateTimeKind.Unspecified) : null;
        }

        /// <summary>
        /// Formats the raw bytes of a MAC address as a colon-separated, upper-case hexadecimal string.
        /// </summary>
        /// <param name="InAddress">The raw bytes of the MAC address.</param>
        internal static string FormatMacAddress(IEnumerable<byte> InAddress)
        {
            return string.Join(":", InAddress.Select(T => T.ToString("X2")));
        }
    }
}
