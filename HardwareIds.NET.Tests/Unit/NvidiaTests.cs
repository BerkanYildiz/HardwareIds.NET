namespace HardwareIds.NET.Tests.Unit
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;

    using global::HardwareIds.NET.Native;

    using Xunit;

    public class NvidiaTests
    {
        private static byte[] Board(string InText)
        {
            var Result = new byte[16];
            Encoding.ASCII.GetBytes(InText).CopyTo(Result, 0);
            return Result;
        }

        private static byte[] FromHex(string InHex)
        {
            return Enumerable.Range(0, InHex.Length / 2).Select(T => Convert.ToByte(InHex.Substring(T * 2, 2), 16)).ToArray();
        }

        [Fact]
        public void InstanceIds_AreRecognisedByTheirVendor()
        {
            Assert.True(Nvidia.IsNvidiaInstanceId(@"PCI\VEN_10DE&DEV_2206&SUBSYS_00000000&REV_A1\4&1&0&0008"));
            Assert.True(Nvidia.IsNvidiaInstanceId(@"pci\ven_10de&dev_2206\4&1&0&0008"));
            Assert.False(Nvidia.IsNvidiaInstanceId(@"PCI\VEN_8086&DEV_191D\3&1&0&10"));
            Assert.False(Nvidia.IsNvidiaInstanceId(@"SWD\VEN_10DE&DEV_2206"));
            Assert.False(Nvidia.IsNvidiaInstanceId(@"PCI\VEN_10DE"));
            Assert.False(Nvidia.IsNvidiaInstanceId(""));
            Assert.False(Nvidia.IsNvidiaInstanceId(null));
        }

        [Fact]
        public void Strings_StopAtTheNullCharacter()
        {
            const string Uuid = "GPU-00000000-1111-2222-3333-444444444444";
            var Buffer = Enumerable.Repeat((byte) 0xCC, 96).ToArray();
            Encoding.ASCII.GetBytes(Uuid).CopyTo(Buffer, 0);
            Buffer[Uuid.Length] = 0;

            Assert.Equal(Uuid, Nvidia.DecodeString(Buffer));
            Assert.Equal("13", Nvidia.DecodeString([(byte) ' ', (byte) '1', (byte) '3', (byte) ' ', 0, (byte) 'X']));
            Assert.Equal("AB", Nvidia.DecodeString([(byte) 'A', (byte) 'B']));
            Assert.Null(Nvidia.DecodeString(new byte[30]));
            Assert.Null(Nvidia.DecodeString([(byte) ' ', (byte) ' ', 0]));
        }

        [Fact]
        public void BoardSerials_AreTextOrHexadecimal()
        {
            var Trailing = Board("1320");
            Trailing[10] = 0x41;

            Assert.Equal("1320000000000", Nvidia.FormatBoardSerial(Board("1320000000000")));
            Assert.Equal("0123456789ABCDEF", Nvidia.FormatBoardSerial(Board("0123456789ABCDEF")));
            Assert.Equal("0102030405060708090A0B0C0D0E0F10", Nvidia.FormatBoardSerial(FromHex("0102030405060708090A0B0C0D0E0F10")));
            Assert.Equal("31333230000000000000410000000000", Nvidia.FormatBoardSerial(Trailing));
            Assert.Equal("20200000000000000000000000000000", Nvidia.FormatBoardSerial(Board("  ")));
            Assert.Null(Nvidia.FormatBoardSerial(new byte[16]));
            Assert.Null(Nvidia.FormatBoardSerial(Enumerable.Repeat((byte) 0xFF, 16).ToArray()));
        }

        [Fact]
        public void Gpus_AreMatchedByTheirPciLocation()
        {
            var Gpus = new List<NvidiaGpuInfo> { new() { Bus = 1, Device = 0, Uuid = "GPU-A" }, new() { Bus = 2, Device = 0, Uuid = "GPU-B" } };

            Assert.Equal("GPU-A", Nvidia.FindGpu(Gpus, 1, 0)?.Uuid);
            Assert.Equal("GPU-B", Nvidia.FindGpu(Gpus, 2, 0)?.Uuid);
            Assert.Null(Nvidia.FindGpu(Gpus, 1, 1));
            Assert.Null(Nvidia.FindGpu(Gpus, 3, 0));

            //
            // NVAPI gives no device number: a GPU only it reported matches any device on its bus.
            //

            var BusOnly = new List<NvidiaGpuInfo> { new() { Bus = 4, SerialNumber = "1320000000000" } };
            Assert.Equal("1320000000000", Nvidia.FindGpu(BusOnly, 4, 0)?.SerialNumber);

            //
            // The PCI segment, when Windows reports it above the 8 bits of the bus, tells GPUs of different domains apart;
            // without it, two GPUs at the same bus and device match neither.
            //

            var Domains = new List<NvidiaGpuInfo> { new() { Domain = 0, Bus = 1, Device = 0, Uuid = "GPU-A" }, new() { Domain = 1, Bus = 1, Device = 0, Uuid = "GPU-B" } };
            Assert.Equal("GPU-B", Nvidia.FindGpu(Domains, 0x101, 0)?.Uuid);
            Assert.Null(Nvidia.FindGpu(Domains, 0x201, 0));
            Assert.Null(Nvidia.FindGpu(Domains, 1, 0));
        }

        [Fact]
        public void BoardSerials_FillTheGpusNvmlReported()
        {
            var Gpus = new List<NvidiaGpuInfo> { new() { Bus = 1, Device = 0, Uuid = "GPU-A" }, new() { Bus = 2, Device = 0, Uuid = "GPU-B", SerialNumber = "NVML" }, new() { Bus = 3, Device = 0 }, new() { Bus = 3, Device = 1 } };
            Nvidia.MergeBoardSerials(Gpus, [new() { Bus = 1, SerialNumber = "S1" }, new() { Bus = 2, SerialNumber = "S2" }, new() { Bus = 3, SerialNumber = "S3" }, new() { Bus = 5, SerialNumber = "S5" }]);

            Assert.Equal(5, Gpus.Count);
            Assert.Equal("S1", Gpus[0].SerialNumber);
            Assert.Equal("NVML", Gpus[1].SerialNumber);
            Assert.Null(Gpus[2].SerialNumber);
            Assert.Null(Gpus[3].SerialNumber);
            Assert.Equal(5u, Gpus[4].Bus);
            Assert.Null(Gpus[4].Device);
            Assert.Null(Gpus[4].Uuid);
            Assert.Equal("S5", Gpus[4].SerialNumber);
        }
    }
}
