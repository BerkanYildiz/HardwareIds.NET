namespace HardwareIds.NET.Structures.Components
{
    using System;
    using System.Text.Json.Serialization;

    public class HwVideo
    {
        /// <summary>
        /// Gets or sets the identifier.
        /// </summary>
        [JsonPropertyName("id")]
        public int Id { get; set; }

        /// <summary>
        /// Gets or sets the name.
        /// </summary>
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        /// <summary>
        /// Gets or sets the resolution width.
        /// </summary>
        [JsonPropertyName("width")]
        public uint Width { get; set; }

        /// <summary>
        /// Gets or sets the resolution height.
        /// </summary>
        [JsonPropertyName("height")]
        public uint Height { get; set; }

        /// <summary>
        /// Gets or sets the refresh rate.
        /// </summary>
        [JsonPropertyName("refresh_rate")]
        public uint RefreshRate { get; set; }

        /// <summary>
        /// Gets or sets the driver date, a calendar date without a time zone.
        /// </summary>
        [JsonPropertyName("driver_date")]
        public DateTime DriverDate { get; set; }

        /// <summary>
        /// Gets or sets the driver version.
        /// </summary>
        [JsonPropertyName("driver_version")]
        public string? DriverVersion { get; set; }

        /// <summary>
        /// Gets or sets the PnP device instance identifier.
        /// </summary>
        [JsonPropertyName("instance_id")]
        public string? InstanceId { get; set; }

        /// <summary>
        /// Gets or sets the board serial number of an NVIDIA GPU, from NVML or else NVAPI; <c>null</c> for other GPUs and
        /// for boards that store none (most GeForce boards).
        /// </summary>
        [JsonPropertyName("serial_number")]
        public string? SerialNumber { get; set; }

        /// <summary>
        /// Gets or sets the UUID of an NVIDIA GPU ("GPU-" followed by a GUID), from NVML; <c>null</c> for other GPUs and
        /// when NVML is not installed.
        /// </summary>
        [JsonPropertyName("uuid")]
        public string? Uuid { get; set; }
    }
}
