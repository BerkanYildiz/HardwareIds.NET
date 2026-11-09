namespace HardwareIds.NET
{
    using System;

    public class HardwareIdsConfig
    {
        /// <summary>
        /// Gets or sets the duration of the network endpoints (Wi-Fi) scan.
        /// </summary>
        public TimeSpan? DurationOfNetworkScan { get; set; }

        /// <summary>
        /// Gets or sets how long the local network devices scan waits for the devices of each subnet to answer (one second by default).
        /// </summary>
        public TimeSpan? DurationOfLocalNetworkScan { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether it should execute and include the neighbor endpoints scan.
        /// </summary>
        public bool? ScanNeighborEndpoints { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether it should execute and include the local network devices scan.
        /// </summary>
        public bool? ScanLocalNetworkDevices { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether it should query the trusted platform module (enabled by default).
        /// </summary>
        public bool? ScanTpm { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether it should read the public keys and certificates of the trusted platform module (enabled by default).
        /// They take most of the time of a scan, hundreds of milliseconds; without them the TPM keeps what TBS and its capabilities report.
        /// </summary>
        public bool? ScanTpmKeys { get; set; }
    }
}
