namespace HardwareIds.NET.Tests.Integration
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.RegularExpressions;

    using global::HardwareIds.NET.Native;
    using global::HardwareIds.NET.Structures.Components;

    using Xunit;

    public class DisplayTests
    {
        [Fact]
        public void VideoControllers_AreEnumeratedWithValidFields()
        {
            var Controllers = HwidFixture.Hwid.VideoControllers;

            Assert.NotEmpty(Controllers);
            Assert.Equal(Enumerable.Range(0, Controllers.Count), Controllers.Select(T => T.Id));

            Assert.All(Controllers, Controller =>
            {
                Assert.False(string.IsNullOrWhiteSpace(Controller.Name));
                Assert.Matches(@"^\d+(\.\d+)+$", Controller.DriverVersion);
                Assert.True(Controller.DriverDate.Year >= 2000);
                Assert.Equal(Controller.Width == 0, Controller.Height == 0);
            });

            //
            // Headless sessions (CI runners, services) have no active display path, so the mode check only applies when there is one.
            //

            Assert.SkipWhen(Controllers.All(T => T.Width == 0), "No active display path in this session.");
            Assert.Contains(Controllers, T => T.Width > 0 && T.Height > 0 && T.RefreshRate > 0);
        }

        [Fact]
        public void VideoControllers_MatchWmi()
        {
            var Rows = Wmi.Query("Win32_VideoController");
            Assert.SkipWhen(Rows is null, "WMI is not available on this machine.");

            var Controllers = HwidFixture.Hwid.VideoControllers;
            Assert.Equal(Rows.Select(T => T.GetString("Name")).OrderBy(T => T), Controllers.Select(T => T.Name).OrderBy(T => T));

            foreach (var Row in Rows)
            {
                var Controller = Controllers.First(T => T.Name == Row.GetString("Name"));

                Assert.Equal(Row.GetString("DriverVersion"), Controller.DriverVersion);
                Assert.Equal(Row.GetString("DriverDate")?.Substring(0, 14), Controller.DriverDate.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));

                //
                // WMI runs in session 0 and can see displays this session cannot, so only compare active modes.
                //

                if (Controller.Width > 0)
                {
                    Assert.Equal(Row.GetNumber("CurrentHorizontalResolution"), Controller.Width);
                    Assert.Equal(Row.GetNumber("CurrentVerticalResolution"), Controller.Height);
                    Assert.Equal(Row.GetNumber("CurrentRefreshRate"), Controller.RefreshRate);
                }
            }
        }

        [Fact]
        public void VideoControllers_ReportNvidiaIdentifiersOnlyForNvidiaGpus()
        {
            Assert.All(HwidFixture.Hwid.VideoControllers.Where(T => !Nvidia.IsNvidiaInstanceId(T.InstanceId)), Controller =>
            {
                Assert.Null(Controller.SerialNumber);
                Assert.Null(Controller.Uuid);
            });
        }

        [Fact]
        public void PciVideoControllers_ReportTheBusAndDeviceOfTheirLocation()
        {
            //
            // NVIDIA GPUs are matched to NVML by the bus number and address of their device node: check both against the
            // location string ("PCI bus 1, device 0, function 0"), whichever GPU this machine has.
            //

            var LocationInfo = new DEVPROPKEY("A45C254E-DF1C-4EFD-8020-67D146A850E0", 15);
            var Checked = 0;

            foreach (var Controller in HwidFixture.Hwid.VideoControllers.Where(T => T.InstanceId!.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)))
            {
                var DevNode = CfgMgr32.LocateDevNode(Controller.InstanceId!);
                Assert.NotNull(DevNode);

                var Location = Regex.Match(CfgMgr32.GetDevNodeProperty(DevNode.Value, LocationInfo) ?? "", @"bus (\d+), device (\d+), function (\d+)");

                if (!Location.Success)
                    continue;

                var BusNumber = CfgMgr32.GetDevNodeUInt32Property(DevNode.Value, CfgMgr32.DEVPKEY_Device_BusNumber);
                var Address = CfgMgr32.GetDevNodeUInt32Property(DevNode.Value, CfgMgr32.DEVPKEY_Device_Address);

                Assert.NotNull(BusNumber);
                Assert.NotNull(Address);
                Assert.Equal(uint.Parse(Location.Groups[1].Value), BusNumber!.Value & 0xFF);
                Assert.Equal(uint.Parse(Location.Groups[2].Value), Address!.Value >> 16);
                Assert.Equal(uint.Parse(Location.Groups[3].Value), Address.Value & 0xFFFF);
                Checked++;
            }

            Assert.SkipWhen(Checked == 0, "No PCI video controller with a location string on this machine.");
        }

        [Fact]
        public void NvidiaGpus_MatchNvidiaSmi()
        {
            var Controllers = HwidFixture.Hwid.VideoControllers.Where(T => Nvidia.IsNvidiaInstanceId(T.InstanceId)).ToList();
            Assert.SkipWhen(Controllers.Count == 0, "No NVIDIA GPU on this machine.");

            var Output = RunNvidiaSmi("--query-gpu=uuid,serial --format=csv,noheader");
            Assert.SkipWhen(Output is null, "nvidia-smi is not installed.");

            //
            // One line per GPU: "GPU-<guid>, <serial>", the serial being "[N/A]" when the board stores none.
            //

            var Expected = Output!
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(T => T.Split(',').Select(Field => Field.Trim()).ToArray())
                .Where(T => T.Length == 2)
                .ToDictionary(T => T[0], T => T[1]);

            Assert.All(Controllers, Controller =>
            {
                Assert.NotNull(Controller.Uuid);
                Assert.Matches("^GPU-[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", Controller.Uuid);
                Assert.True(Expected.TryGetValue(Controller.Uuid!, out var Serial), $"nvidia-smi does not report {Controller.Uuid}.");

                // A board NVML has no serial for may still get one from NVAPI, so only a serial nvidia-smi reports is compared.
                if (!Serial!.StartsWith("[", StringComparison.Ordinal))
                    Assert.Equal(Serial, Controller.SerialNumber);
            });
        }

        private static string? RunNvidiaSmi(string InArguments)
        {
            var SmiPath = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");

            if (!File.Exists(SmiPath))
                return null;

            using var Smi = Process.Start(new ProcessStartInfo(SmiPath, InArguments) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
            var Output = Smi.StandardOutput.ReadToEnd();
            Smi.WaitForExit();
            return Smi.ExitCode == 0 ? Output : null;
        }

        [Fact]
        public void Monitors_HaveValidEdidFields()
        {
            var Monitors = HwidFixture.Hwid.Monitors;
            Assert.SkipWhen(Monitors.Count == 0, "No monitor with an EDID block is attached to this machine.");

            Assert.Equal(Enumerable.Range(0, Monitors.Count), Monitors.Select(T => T.Id));

            Assert.All(Monitors, Monitor =>
            {
                Assert.Matches("^[A-Z]{3}$", Monitor.Manufacturer);
                Assert.Matches("^[0-9A-F]{4}$", Monitor.Product);
                Assert.NotNull(Monitor.Name);
                Assert.NotNull(Monitor.SerialNumber);
            });
        }

        [Fact]
        public void Monitors_MatchWmi()
        {
            var Rows = Wmi.Query("WmiMonitorID", @"root\wmi");
            Assert.SkipWhen(Rows is null, "The WMI monitor provider is not available on this machine.");

            var Monitors = HwidFixture.Hwid.Monitors;
            Assert.Equal(Rows.Count, Monitors.Count);

            var Expected = Rows.Select(T => (
                Manufacturer: HwMonitor.ArrayToString(T["ManufacturerName"] as ushort[]),
                Product: HwMonitor.ArrayToString(T["ProductCodeID"] as ushort[]),
                Serial: HwMonitor.ArrayToString(T["SerialNumberID"] as ushort[]),
                Name: HwMonitor.ArrayToString(T["UserFriendlyName"] as ushort[]))).OrderBy(T => T.ToString());

            var Actual = Monitors.Select(T => (Manufacturer: T.Manufacturer, Product: T.Product, Serial: T.SerialNumber, Name: T.Name)).OrderBy(T => T.ToString());

            Assert.Equal(Expected, Actual);
        }
    }
}
