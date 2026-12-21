namespace HardwareIds.NET.Tests.Unit
{
    using System;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Text.Json;
    using System.Threading;

    using global::HardwareIds.NET.Native;
    using global::HardwareIds.NET.Structures;
    using global::HardwareIds.NET.Structures.Components;

    using Xunit;

    public class TpmTests
    {
        /// <summary>
        /// Builds a synthetic capability reply with explicit big-endian fields.
        /// </summary>
        private static byte[] Response(uint InCapability, uint InCount, byte[] InEntries, bool InMore = false)
        {
            var Bytes = new byte[19 + InEntries.Length];
            Bytes[0] = 0x80;
            Bytes[1] = 0x01;
            Write(Bytes, 2, (uint) Bytes.Length);
            Bytes[10] = InMore ? (byte) 1 : (byte) 0;
            Write(Bytes, 11, InCapability);
            Write(Bytes, 15, InCount);
            InEntries.CopyTo(Bytes, 19);
            return Bytes;
        }

        /// <summary>
        /// Writes a synthetic 32-bit TPM wire value.
        /// </summary>
        private static void Write(byte[] InBytes, int InOffset, uint InValue)
        {
            InBytes[InOffset] = (byte) (InValue >> 24);
            InBytes[InOffset + 1] = (byte) (InValue >> 16);
            InBytes[InOffset + 2] = (byte) (InValue >> 8);
            InBytes[InOffset + 3] = (byte) InValue;
        }

        [Fact]
        public void NativeStructures_MatchWindowsLayouts()
        {
            Assert.Equal(16, Marshal.SizeOf<TPM_DEVICE_INFO>());
            Assert.Equal(8, Marshal.SizeOf<TBS_CONTEXT_PARAMS2>());
            Assert.Equal(IntPtr.Size * 2 + 8, Marshal.SizeOf<NCryptKeyName>());
            Assert.Equal(IntPtr.Size == 8 ? 40 : 20, Marshal.SizeOf<CERT_CONTEXT>());
            Assert.Equal(IntPtr.Size == 8 ? 48 : 28, Marshal.SizeOf<CRYPT_KEY_PROV_INFO>());
            Assert.Equal(IntPtr.Size == 8 ? 64 : 32, Marshal.OffsetOf<CERT_INFO_PREFIX>(nameof(CERT_INFO_PREFIX.NotBefore)).ToInt32());
        }

        [Fact]
        public void CapabilityCommand_UsesTheTpmWireFormat()
        {
            Assert.Equal(new byte[] { 0x80, 1, 0, 0, 0, 22, 0, 0, 1, 0x7A, 0, 0, 0, 6, 0, 0, 1, 0, 0, 0, 0, 64 }, Tpm.BuildCapabilityCommand(6, 0x100, 64));
        }

        [Fact]
        public void Capability_PropertiesRetainUnsignedValuesAndAdvancePages()
        {
            var Device = new HwTpm();
            var Page = Response(6, 2, [0, 0, 1, 5, 0x49, 0x4E, 0x54, 0x43, 0, 0, 1, 6, 0xFF, 0xFF, 0xFF, 0xFF], true);
            Assert.True(Tpm.ParseCapability(Page, 6, 0x100, Device, out var More, out var Next));
            Assert.True(More);
            Assert.Equal(0x107u, Next);
            Assert.Equal(0x494E5443u, Device.Properties[0].Value);
            Assert.Equal(uint.MaxValue, Device.Properties[1].Value);
            Assert.True(Tpm.ParseCapability(Response(6, 1, [0, 0, 1, 7, 0, 0, 0, 1]), 6, Next, Device, out More, out Next));
            Assert.False(More);
            Assert.Equal(3, Device.Properties.Count);
        }

        [Fact]
        public void Capability_AlgorithmsAndPcrSelectionsUseDifferentEntryLayouts()
        {
            var Device = new HwTpm();
            Assert.True(Tpm.ParseCapability(Response(0, 2, [0, 1, 0, 0, 0, 9, 0, 0xB, 0, 0, 0, 4]), 0, 0, Device, out _, out _));
            Assert.Equal(1u, Device.Algorithms[0].Algorithm);
            Assert.Equal(9u, Device.Algorithms[0].Attributes);
            Assert.True(Tpm.ParseCapability(Response(5, 2, [0, 4, 3, 0, 0, 0, 0, 0xB, 3, 0xFF, 0xFF, 0xFF]), 5, 0, Device, out _, out _));
            Assert.Equal("000000", Device.PcrBanks[0].Selection);
            Assert.Equal("FFFFFF", Device.PcrBanks[1].Selection);
        }

        [Fact]
        public void Capability_RejectsEveryTruncationWithoutPublishingPartialResults()
        {
            var Complete = Response(6, 2, [0, 0, 1, 5, 0x49, 0x4E, 0x54, 0x43, 0, 0, 1, 6, 0, 0, 0, 0]);

            for (var Length = 0; Length < Complete.Length; Length++)
            {
                var Bytes = Complete.Take(Length).ToArray();
                if (Length >= 6) Write(Bytes, 2, (uint) Length);
                var Device = new HwTpm { Properties = [new HwTpmProperty { Property = 1, Value = 2 }] };
                Assert.False(Tpm.ParseCapability(Bytes, 6, 0x100, Device, out var More, out var Next));
                Assert.False(More);
                Assert.Equal(0x100u, Next);
                Assert.Single(Device.Properties);
            }
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 2)]
        [InlineData(5, 1)]
        [InlineData(9, 1)]
        [InlineData(10, 2)]
        [InlineData(14, 5)]
        [InlineData(15, 255)]
        [InlineData(18, 2)]
        public void Capability_RejectsMalformedHeadersAndCounts(int InOffset, byte InValue)
        {
            var Page = Response(6, 1, [0, 0, 1, 5, 0x49, 0x4E, 0x54, 0x43]);
            Page[InOffset] = InValue;
            Assert.False(Tpm.ParseCapability(Page, 6, 0x100, new HwTpm(), out _, out _));
        }

        [Fact]
        public void Capability_RejectsNonprogressingDuplicateAndOverflowPages()
        {
            Assert.False(Tpm.ParseCapability(Response(6, 0, [], true), 6, 0x100, new HwTpm(), out _, out _));
            Assert.False(Tpm.ParseCapability(Response(6, 1, [0, 0, 1, 0, 0, 0, 0, 0]), 6, 0x101, new HwTpm(), out _, out _));
            Assert.False(Tpm.ParseCapability(Response(6, 2, [0, 0, 1, 5, 0, 0, 0, 0, 0, 0, 1, 5, 0, 0, 0, 0]), 6, 0x100, new HwTpm(), out _, out _));
            Assert.False(Tpm.ParseCapability(Response(6, 1, [255, 255, 255, 255, 0, 0, 0, 0]), 6, 0, new HwTpm(), out _, out _));
            Assert.False(Tpm.ParseCapability(Response(7, 0, []), 7, 0, new HwTpm(), out _, out _));
        }

        [Fact]
        public void Capability_RejectsInvalidPcrLengthsAndTrailingData()
        {
            Assert.False(Tpm.ParseCapability(Response(5, 1, [0, 0xB, 4, 255, 255, 255]), 5, 0, new HwTpm(), out _, out _));
            Assert.False(Tpm.ParseCapability(Response(5, 1, [0, 0xB, 0]), 5, 0, new HwTpm(), out _, out _));
            Assert.False(Tpm.ParseCapability(Response(6, 0, [1]), 6, 0, new HwTpm(), out _, out _));
            Assert.True(Tpm.ParseCapability(Response(6, 0, []), 6, 0, new HwTpm(), out var More, out var Next));
            Assert.False(More);
            Assert.Equal(0u, Next);
        }

        [Fact]
        public void Properties_DistinguishUnknownFlagsFromFalseAndDecodeBigEndianText()
        {
            var Device = new HwTpm();
            Tpm.ApplyProperties(Device);
            Assert.Null(Device.IsOwnerAuthSet);
            Assert.Null(Device.IsInLockout);
            Assert.Null(Device.LockoutCounter);
            Assert.Null(Device.Manufacturer);
            Device.Properties = [new HwTpmProperty { Property = 0x105, Value = 0x49465800 }, new HwTpmProperty { Property = 0x200, Value = 0x205 }, new HwTpmProperty { Property = 0x20E, Value = 7 }];
            Tpm.ApplyProperties(Device);
            Assert.Equal("IFX", Device.Manufacturer);
            Assert.True(Device.IsOwnerAuthSet);
            Assert.False(Device.IsEndorsementAuthSet);
            Assert.True(Device.IsLockoutAuthSet);
            Assert.True(Device.IsInLockout);
            Assert.Equal(7u, Device.LockoutCounter);
            Assert.Equal("INTC", Tpm.DecodeManufacturer(0x494E5443));
        }

        [Fact]
        public void PublicBlob_RetainsOriginalBytesAndHashesTheDocumentedEncoding()
        {
            var Key = new HwTpmKey();
            var Blob = new byte[24 + 3 + 256];
            new byte[] { 0x52, 0x53, 0x41, 0x31, 0, 8, 0, 0 }.CopyTo(Blob, 0);
            BitConverter.GetBytes(3u).CopyTo(Blob, 8);
            BitConverter.GetBytes(256u).CopyTo(Blob, 12);
            Assert.True(Tpm.SetPublicBlob(Key, Blob));
            Assert.Equal("RSA", Key.Algorithm);
            Assert.Equal(2048u, Key.Length);
            Assert.Equal(Blob, Convert.FromBase64String(Key.PublicKeyBlob!));
            using var Hash = SHA256.Create();
            Assert.Equal(BitConverter.ToString(Hash.ComputeHash(Blob)).Replace("-", "").ToLowerInvariant(), Key.PublicKeySha256);
            Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), [1]));
        }

        [Fact]
        public void PublicBlob_RecognizesP521WithoutOverwritingProviderMetadata()
        {
            var Key = new HwTpmKey();
            var Blob = new byte[8 + 2 * 66];
            new byte[] { 0x45, 0x43, 0x53, 0x35, 66, 0, 0, 0 }.CopyTo(Blob, 0);
            Assert.True(Tpm.SetPublicBlob(Key, Blob));
            Assert.Equal("ECDSA", Key.Algorithm);
            Assert.Equal(521u, Key.Length);
            Key.Algorithm = "ECDSA_P521";
            Assert.True(Tpm.SetPublicBlob(Key, Blob));
            Assert.Equal("ECDSA_P521", Key.Algorithm);
        }

        [Theory]
        [InlineData(2030)]
        [InlineData(9999)]
        public void Certificate_ExposesDerIdentityAndUtcValidityWithoutTrustValidation(int InYear)
        {
            using var Key = RSA.Create(2048);
            var Request = new CertificateRequest("CN=Synthetic TPM Certificate", Key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var Certificate = Request.CreateSelfSigned(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(InYear, 12, 31, 23, 59, 59, TimeSpan.Zero));
            var Der = Certificate.Export(X509ContentType.Cert);
            var Parsed = Tpm.ParseCertificate(Der, "Synthetic");
            Assert.NotNull(Parsed);
            Assert.Equal(Certificate.Subject, Parsed.Subject);
            Assert.Equal(Certificate.SerialNumber, Parsed.SerialNumber);
            Assert.Equal("2025-01-01T00:00:00Z", Parsed.NotBefore);
            Assert.Equal(InYear + "-12-31T23:59:59Z", Parsed.NotAfter);
            Assert.Equal("1.2.840.113549.1.1.1", Parsed.PublicKeyAlgorithm);
            Assert.Equal(Tpm.Sha256(Der), Parsed.Sha256);
            Assert.Equal(Der, Convert.FromBase64String(Parsed.Der!));
            Assert.Null(Tpm.ParseCertificate([1, 2, 3], "Invalid"));
        }

        [Fact]
        public void Certificate_WithoutASubjectIsNamedByItsAlternativeName()
        {
            //
            // A synthetic EK certificate: empty subject, TPM version, model and manufacturer in the directory name of its SAN.
            // Windows versions that do not know the TCG attributes print their OIDs, so only the values are compared.
            //

            var Parsed = Tpm.ParseCertificate(Convert.FromBase64String("MIIBdTCCARygAwIBAgIEAQIDBDAKBggqhkjOPQQDAjAuMRIwEAYDVQQKEwlTeW50aGV0aWMxGDAWBgNVBAMTD1N5bnRoZXRpYyBFSyBDQTAeFw0yNTAxMDEwMDAwMDBaFw00OTEyMzEyMzU5NTlaMAAwWTATBgcqhkjOPQIBBggqhkjOPQMBBwNCAAStwcoKmoQi9wcZG8MhKjrDELXtNQRcGmM84PUdTH8dLysN1HXY3nyGoaKP+yJ6LQTFlgjSwDcc1CU3kBM+62cjo1YwVDBSBgNVHREBAf8ESDBGpEQwQjEWMBQGBWeBBQIBDAtpZDo1NDQ1NTM1NDEQMA4GBWeBBQICDAVTWU5USDEWMBQGBWeBBQIDDAtpZDowMDAxMDAwMDAKBggqhkjOPQQDAgNHADBEAiBAcqOPbGxNNSYSUYvolGlgWtLzam8HYHiGeNL3urXUrAIgAyhd8A5RzsHF9VvUG8X5/OwZO9bUEIHV96stFHoe4ws="), "Synthetic");
            Assert.NotNull(Parsed);
            Assert.Matches("^[^,]+=id:00010000, [^,]+=SYNTH, [^,]+=id:54455354$", Parsed.Subject);
            Assert.Equal("CN=Synthetic EK CA, O=Synthetic", Parsed.Issuer);
        }

        [Fact]
        public void TpmJson_RoundTripsNestedPublicMaterialAndIgnoresConvenienceGetter()
        {
            var Hwid = new Hwid { Tpms = [new HwTpm { Version = "2.0", IsInLockout = false, Keys = [new HwTpmKey { Name = "Synthetic", PublicKeyBlob = "AQID", Certificates = [new HwTpmCertificate { Source = "KeyProperty", Der = "AQID" }] }], Errors = [new HwTpmError { Operation = "Denied", Source = "NCrypt", Code = 0x80090010 }] }] };
            var Json = JsonSerializer.Serialize(Hwid);
            Assert.DoesNotContain("\"Tpm\"", Json);
            Assert.DoesNotContain("\"tpm\"", Json);
            Assert.Equal(Json, JsonSerializer.Serialize(JsonSerializer.Deserialize<Hwid>(Json)));
            using var Document = JsonDocument.Parse(Json);
            var Device = Document.RootElement.GetProperty("tpms")[0];
            Assert.Equal(JsonValueKind.Null, Device.GetProperty("manufacturer_id").ValueKind);
            Assert.False(Device.GetProperty("is_in_lockout").GetBoolean());
            Assert.Equal("AQID", Device.GetProperty("keys")[0].GetProperty("certificates")[0].GetProperty("der").GetString());
        }

        [Fact]
        public void CancelledCollector_DoesNotQueryTheTpm()
        {
            var Hwid = new Hwid();
            HardwareIds.RetrieveTpms(Hwid, InCancellationToken: new CancellationToken(true));
            Assert.Empty(Hwid.Tpms);
        }

        [Fact]
        public void TransientReads_RetryWithABoundAndPreservePermanentFailures()
        {
            var Calls = 0;
            Assert.Equal(0u, Tpm.RetryRead(() => ++Calls < 2 ? 0x909u : 0u, TestContext.Current.CancellationToken));
            Assert.Equal(2, Calls);
            Calls = 0;
            Assert.Equal(0x922u, Tpm.RetryRead(() => { Calls++; return 0x922u; }, TestContext.Current.CancellationToken));
            Assert.Equal(4, Calls);
            Calls = 0;
            Assert.Equal(0x80090010u, Tpm.RetryRead(() => { Calls++; return 0x80090010u; }, TestContext.Current.CancellationToken));
            Assert.Equal(1, Calls);
            Calls = 0;
            Assert.Equal(1223u, Tpm.RetryRead(() => { Calls++; return 0x909u; }, new CancellationToken(true)));
            Assert.Equal(0, Calls);
        }

        [Theory]
        [InlineData("IBM\0\0", 0x49424D00u, "IBM")]
        [InlineData("INTC\0", 0x494E5443u, "INTC")]
        [InlineData("IFX \0", 0x49465820u, "IFX")]
        public void ProviderManufacturer_DecodesUtf16RatherThanADword(string InText, uint InId, string InName)
        {
            var Device = new HwTpm();
            Assert.True(Tpm.ApplyManufacturer(Device, Encoding.Unicode.GetBytes(InText)));
            Assert.Equal(InId, Device.ManufacturerId);
            Assert.Equal(InName, Device.Manufacturer);
        }

        [Fact]
        public void ProviderIdentity_RejectsMalformedDataAndKeepsKnownFirmware()
        {
            var Device = new HwTpm { Manufacturer = "Existing", FirmwareVersion1 = 1 };
            foreach (var Bytes in new[] { new byte[] { 1, 0, 0, 0 }, Encoding.Unicode.GetBytes("INTC"), Encoding.Unicode.GetBytes("I\0BM\0"), Encoding.Unicode.GetBytes("ABCDE\0"), new byte[] { 0, 0 } })
                Assert.False(Tpm.ApplyManufacturer(Device, Bytes));
            Assert.Equal("Existing", Device.Manufacturer);
            Assert.True(Tpm.ApplyFirmware(Device, [0x19, 0x20, 0x23, 0x10, 0x16, 0, 0x36, 0x36]));
            Assert.Equal(1u, Device.FirmwareVersion1);
            Assert.Equal(0x00163636u, Device.FirmwareVersion2);
            Device.FirmwareVersion1 = null;
            Assert.True(Tpm.ApplyFirmware(Device, [0x19, 0x20, 0x23, 0x10, 0x16, 0, 0x36, 0x36]));
            Assert.Equal(0x20191023u, Device.FirmwareVersion1);
            Assert.False(Tpm.ApplyFirmware(Device, new byte[7]));
        }

        [Fact]
        public void Capability_PcrBanksMayBeUnsortedButCannotBeDuplicatedOrPaged()
        {
            var Device = new HwTpm();
            Assert.True(Tpm.ParseCapability(Response(5, 2, [0, 0xB, 3, 255, 255, 255, 0, 4, 3, 0, 0, 0]), 5, 0, Device, out _, out _));
            Assert.Equal(new uint[] { 11, 4 }, Device.PcrBanks.Select(T => T.Algorithm));
            Assert.False(Tpm.ParseCapability(Response(5, 2, [0, 4, 3, 0, 0, 0, 0, 4, 3, 0, 0, 0]), 5, 0, new HwTpm(), out _, out _));
            Assert.False(Tpm.ParseCapability(Response(5, 1, [0, 4, 3, 0, 0, 0], true), 5, 0, new HwTpm(), out _, out _));
        }

        [Fact]
        public void Capability_RejectsCrossGroupPropertiesAndExcessiveCounts()
        {
            Assert.False(Tpm.ParseCapability(Response(6, 1, [0, 0, 2, 0, 0, 0, 0, 0]), 6, 0x100, new HwTpm(), out _, out _));
            Assert.False(Tpm.ParseCapability(Response(0, 65, new byte[65 * 6]), 0, 0, new HwTpm(), out _, out _));
        }

        [Fact]
        public void PublicBlob_RejectsTruncationOverflowAndPrivateKeyHeaders()
        {
            var Rsa = new byte[24 + 3 + 256];
            new byte[] { 0x52, 0x53, 0x41, 0x31, 0, 8, 0, 0, 3, 0, 0, 0, 0, 1, 0, 0 }.CopyTo(Rsa, 0);
            Assert.True(Tpm.SetPublicBlob(new HwTpmKey(), Rsa));

            for (var Length = 0; Length < Rsa.Length; Length++)
            {
                var Key = new HwTpmKey();
                Assert.False(Tpm.SetPublicBlob(Key, Rsa.Take(Length).ToArray()));
                Assert.Null(Key.PublicKeyBlob);
                Assert.Null(Key.Length);
            }

            Rsa[16] = 1;
            Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), Rsa));
            Rsa[16] = 0;
            Rsa[3] = 0x32;
            Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), Rsa));
            Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), [0x45, 0x43, 0x53, 0x31, 255, 255, 255, 255]));
            Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), [0x45, 0x43, 0x53, 0x35, 66, 0, 0, 0]));
        }

        [Fact]
        public void PublicBlob_GenericCurvesDoNotInventABitLength()
        {
            var Blob = new byte[8 + 2 * 66];
            new byte[] { 0x45, 0x43, 0x44, 0x50, 66, 0, 0, 0 }.CopyTo(Blob, 0);
            var Key = new HwTpmKey();
            Assert.True(Tpm.SetPublicBlob(Key, Blob));
            Assert.Equal("ECDSA", Key.Algorithm);
            Assert.Null(Key.Length);
        }

        [Fact]
        public void PublicBlob_FullEccIncludesCurveParametersAndExactFieldBits()
        {
            var Blob = new byte[32 + 7 * 66 + 66 + 1];
            new byte[] { 0x45, 0x43, 0x4B, 0x50, 1, 0, 0, 0, 1, 0, 0, 0 }.CopyTo(Blob, 0);
            BitConverter.GetBytes(66u).CopyTo(Blob, 16);
            BitConverter.GetBytes(66u).CopyTo(Blob, 20);
            BitConverter.GetBytes(1u).CopyTo(Blob, 24);
            Blob[32] = 1;
            var Key = new HwTpmKey();
            Assert.True(Tpm.SetPublicBlob(Key, Blob));
            Assert.Equal("ECDH", Key.Algorithm);
            Assert.Equal(521u, Key.Length);
            Assert.Equal(Blob, Convert.FromBase64String(Key.PublicKeyBlob!));

            for (var Length = 0; Length < Blob.Length; Length++)
                Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), Blob.Take(Length).ToArray()));

            Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), Blob.Concat(new byte[66]).ToArray()));
            Blob[3] = 0x56;
            Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), Blob));
            Blob[3] = 0x50;
            BitConverter.GetBytes(uint.MaxValue).CopyTo(Blob, 16);
            Assert.False(Tpm.SetPublicBlob(new HwTpmKey(), Blob));
        }

        [Fact]
        public void Certificate_RejectsPfxAndTrailingData()
        {
            using var Key = RSA.Create(2048);
            var Request = new CertificateRequest("CN=Synthetic", Key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var Certificate = Request.CreateSelfSigned(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Assert.Null(Tpm.ParseCertificate(Certificate.Export(X509ContentType.Pfx), "Pfx"));
            var Der = Certificate.Export(X509ContentType.Cert);
            Assert.NotNull(Tpm.ParseCertificate(Der, "Der"));
            Assert.Null(Tpm.ParseCertificate(Der.Concat(new byte[] { 0 }).ToArray(), "Trailing"));
            Assert.False(Tpm.IsDerSequence([0x30, 0x80, 0, 0]));
            Assert.False(Tpm.IsDerSequence([0x30, 0x81, 1, 0]));
            Assert.False(Tpm.IsDerSequence([0x30, 0x84, 255, 255, 255, 255]));
        }

        [Fact]
        public void CancelledPropertyRead_DoesNotCallCngOrReportAnAccessError()
        {
            var Device = new HwTpm();
            var Method = typeof(Tpm).GetMethod("GetProperty", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            Assert.Null(Method.Invoke(null, [IntPtr.Zero, "Length", Device, "Cancelled", new CancellationToken(true)]));
            Assert.Empty(Device.Errors);
        }

        /// <summary>
        /// Creates a synthetic self-signed ECDSA certificate in DER.
        /// </summary>
        private static byte[] SyntheticCertificate(string InName)
        {
            using var Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var Request = new CertificateRequest("CN=" + InName, Key, HashAlgorithmName.SHA256);
            using var Certificate = Request.CreateSelfSigned(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
            return Certificate.Export(X509ContentType.Cert);
        }

        /// <summary>
        /// Encodes handles as the entries of a TPM_CAP_HANDLES reply.
        /// </summary>
        private static byte[] HandleEntries(params uint[] InHandles)
        {
            var Bytes = new byte[InHandles.Length * 4];

            for (var I = 0; I < InHandles.Length; I++)
                Write(Bytes, I * 4, InHandles[I]);

            return Bytes;
        }

        /// <summary>
        /// Builds a synthetic TPM2_NV_ReadPublic reply with a SHA-256 name.
        /// </summary>
        private static byte[] NvPublicResponse(uint InIndex, uint InAttributes, int InSize, int InPolicySize = 0)
        {
            var Bytes = new byte[12 + 14 + InPolicySize + 2 + 34];
            Bytes[0] = 0x80;
            Bytes[1] = 0x01;
            Write(Bytes, 2, (uint) Bytes.Length);
            Bytes[11] = (byte) (14 + InPolicySize);
            Write(Bytes, 12, InIndex);
            Bytes[17] = 0x0B;
            Write(Bytes, 18, InAttributes);
            Bytes[23] = (byte) InPolicySize;
            Bytes[24 + InPolicySize] = (byte) (InSize >> 8);
            Bytes[25 + InPolicySize] = (byte) InSize;
            Bytes[27 + InPolicySize] = 34;
            return Bytes;
        }

        /// <summary>
        /// Builds a synthetic password-session TPM2_NV_Read reply.
        /// </summary>
        private static byte[] NvReadResponse(byte[] InData)
        {
            var Bytes = new byte[16 + InData.Length + 5];
            Bytes[0] = 0x80;
            Bytes[1] = 0x02;
            Write(Bytes, 2, (uint) Bytes.Length);
            Write(Bytes, 10, (uint) (2 + InData.Length));
            Bytes[14] = (byte) (InData.Length >> 8);
            Bytes[15] = (byte) InData.Length;
            InData.CopyTo(Bytes, 16);
            Bytes[18 + InData.Length] = 1;
            return Bytes;
        }

        [Fact]
        public void NvCommands_UseTheTpmWireFormat()
        {
            Assert.Equal(new byte[] { 0x80, 0x01, 0, 0, 0, 14, 0, 0, 0x01, 0x69, 0x01, 0xC0, 0x01, 0x00 }, Tpm.BuildNvReadPublicCommand(0x01C00100));
            Assert.Equal(new byte[]
            {
                0x80, 0x02, 0, 0, 0, 35, 0, 0, 0x01, 0x4E,
                0x01, 0xC0, 0x00, 0x02, 0x01, 0xC0, 0x00, 0x02,
                0, 0, 0, 9, 0x40, 0, 0, 0x09, 0, 0, 0, 0, 0,
                0x03, 0x81, 0x08, 0x00,
            }, Tpm.BuildNvReadCommand(0x01C00002, 0x381, 0x800));
        }

        [Fact]
        public void Handles_AdvancePagesAndRejectForeignOrUnorderedHandles()
        {
            var Handles = new System.Collections.Generic.List<uint>();
            Assert.True(Tpm.ParseHandles(Response(1, 2, HandleEntries(0x01C00002, 0x01C0000A), true), 0x01C00000, Handles, out var More, out var Next));
            Assert.Equal([0x01C00002u, 0x01C0000Au], Handles);
            Assert.True(More);
            Assert.Equal(0x01C0000Bu, Next);
            Assert.True(Tpm.ParseHandles(Response(1, 0, []), 0x01C00100, Handles, out More, out Next));
            Assert.False(More);
            Assert.Equal(0x01C00100u, Next);

            Assert.False(Tpm.ParseHandles(Response(1, 2, HandleEntries(0x01C0000A, 0x01C00002)), 0x01C00000, Handles, out _, out _));
            Assert.False(Tpm.ParseHandles(Response(1, 1, HandleEntries(0x01BFFFFF)), 0x01C00000, Handles, out _, out _));
            Assert.False(Tpm.ParseHandles(Response(1, 1, HandleEntries(0x81000001)), 0x01C00000, Handles, out _, out _));
            Assert.False(Tpm.ParseHandles(Response(1, 2, HandleEntries(0x01C00002)), 0x01C00000, Handles, out _, out _));
            Assert.False(Tpm.ParseHandles(Response(1, 0, [], true), 0x01C00000, Handles, out _, out _));
            Assert.False(Tpm.ParseHandles(Response(6, 1, HandleEntries(0x01C00002)), 0x01C00000, Handles, out _, out _));
            Assert.Equal(2, Handles.Count);
        }

        [Fact]
        public void NvPublic_ReturnsTheAttributesAndSizeOfTheRequestedIndexOnly()
        {
            var Valid = NvPublicResponse(0x01C00100, 0x62070408, 1979);
            Assert.True(Tpm.ParseNvPublic(Valid, 0x01C00100, out var Attributes, out var Size));
            Assert.Equal(0x62070408u, Attributes);
            Assert.Equal(1979u, Size);
            Assert.True(Tpm.ParseNvPublic(NvPublicResponse(0x01C00002, 0x62070408, 897, 32), 0x01C00002, out _, out Size));
            Assert.Equal(897u, Size);
            Assert.False(Tpm.ParseNvPublic(Valid, 0x01C00101, out _, out _));

            for (var Length = 0; Length < Valid.Length; Length++)
            {
                var Truncated = Valid.Take(Length).ToArray();

                if (Truncated.Length >= 6)
                    Write(Truncated, 2, (uint) Truncated.Length);

                Assert.False(Tpm.ParseNvPublic(Truncated, 0x01C00100, out _, out _));
            }

            var Mismatched = (byte[]) Valid.Clone();
            Mismatched[11]++;
            Assert.False(Tpm.ParseNvPublic(Mismatched, 0x01C00100, out _, out _));
            var Trailing = Valid.Concat(new byte[1]).ToArray();
            Write(Trailing, 2, (uint) Trailing.Length);
            Assert.False(Tpm.ParseNvPublic(Trailing, 0x01C00100, out _, out _));
        }

        [Fact]
        public void NvIndex_IsReadOnlyWhenAFailedAuthorizationCannotCountTowardLockout()
        {
            const uint Certificate = 0x62070408;
            Assert.True(Tpm.CanReadNvIndex(Certificate));
            Assert.False(Tpm.CanReadNvIndex(Certificate & ~0x02000000u));
            Assert.False(Tpm.CanReadNvIndex(Certificate & ~0x00040000u));
            Assert.False(Tpm.CanReadNvIndex(Certificate & ~0x20000000u));
            Assert.False(Tpm.CanReadNvIndex(Certificate | 0x10000000u));
            Assert.False(Tpm.CanReadNvIndex(Certificate | 0x00000010u));
        }

        [Fact]
        public void NvRead_ReturnsExactlyTheRequestedBytes()
        {
            var Data = Enumerable.Range(0, 300).Select(T => (byte) T).ToArray();
            Assert.Equal(Data, Tpm.ParseNvRead(NvReadResponse(Data), 300));
            Assert.Null(Tpm.ParseNvRead(NvReadResponse(Data), 512));
            var Untagged = NvReadResponse(Data);
            Untagged[1] = 0x01;
            Assert.Null(Tpm.ParseNvRead(Untagged, 300));
            var Overflowing = NvReadResponse(Data);
            Write(Overflowing, 10, 0x10000);
            Assert.Null(Tpm.ParseNvRead(Overflowing, 300));
            var Truncated = NvReadResponse(Data).Take(100).ToArray();
            Write(Truncated, 2, 100);
            Assert.Null(Tpm.ParseNvRead(Truncated, 300));
        }

        [Fact]
        public void DerSequences_SplitConcatenatedCertificatesAndStopAtPaddingOrPartialData()
        {
            var First = SyntheticCertificate("First");
            var Second = SyntheticCertificate("Second");
            var Data = First.Concat(Second).Concat(Enumerable.Repeat((byte) 0xFF, 37)).ToArray();
            var Items = new System.Collections.Generic.List<byte[]>();
            Assert.Equal(First.Length + Second.Length, Tpm.SplitDerSequences(Data, 0, Items));
            Assert.Equal([First, Second], Items);
            Assert.True(Tpm.IsNvPadding(Data, First.Length + Second.Length));
            Assert.False(Tpm.IsNvPadding(Data, First.Length));

            Items.Clear();
            Assert.Equal(First.Length, Tpm.SplitDerSequences(Data.Take(First.Length + 10).ToArray(), 0, Items));
            Assert.Single(Items);
            Assert.Equal(0, Tpm.SplitDerSequences([0x30, 0x84, 0xFF, 0xFF, 0xFF, 0xFF], 0, Items));
            Assert.Equal(0, Tpm.SplitDerSequences([0x30, 0x80, 0, 0], 0, Items));
            Assert.Equal(0, Tpm.SplitDerSequences([0x02, 0x01, 0], 0, Items));
            Assert.Single(Items);
        }

        [Fact]
        public void NvCertificates_FollowAChainCertificateIntoTheNextIndex()
        {
            var Ek = SyntheticCertificate("EK");
            var Rom = SyntheticCertificate("ROM CA");
            var Kernel = SyntheticCertificate("Kernel CA");
            var Ptt = SyntheticCertificate("PTT CA");
            var Chain = Rom.Concat(Kernel).Concat(Ptt).ToArray();
            var Split = Rom.Length + 50;
            var Device = new HwTpm();
            Tpm.AddNvCertificates(Device,
            [
                new(0x01C00002, Ek.Concat(new byte[16]).ToArray()),
                new(0x01C0000A, null),
                new(0x01C00100, Chain.Take(Split).ToArray()),
                new(0x01C00101, Chain.Skip(Split).Concat(Enumerable.Repeat((byte) 0xFF, 8)).ToArray()),
            ]);

            Assert.Empty(Device.Errors);
            Assert.Equal(["CN=EK", "CN=ROM CA", "CN=Kernel CA", "CN=PTT CA"], Device.Certificates.Select(T => T.Subject));
            Assert.Equal(["NV/0x01C00002", "NV/0x01C00100", "NV/0x01C00100", "NV/0x01C00101"], Device.Certificates.Select(T => T.Source));
            Assert.Equal(Tpm.Sha256(Kernel), Device.Certificates[2].Sha256);
        }

        [Fact]
        public void NvCertificates_ReportABrokenChainAndForeignData()
        {
            var Rom = SyntheticCertificate("ROM CA");
            var Kernel = SyntheticCertificate("Kernel CA");
            var Chain = Rom.Concat(Kernel).ToArray();
            var Device = new HwTpm();
            Tpm.AddNvCertificates(Device,
            [
                new(0x01C00100, Chain.Take(Rom.Length + 10).ToArray()),
                new(0x01C00102, Chain.Skip(Rom.Length + 10).ToArray()),
            ]);

            Assert.Equal(["CN=ROM CA"], Device.Certificates.Select(T => T.Subject));
            Assert.Equal(["NV/0x01C00100/Certificate", "NV/0x01C00102/Certificate"], Device.Errors.Select(T => T.Operation));
            Assert.All(Device.Errors, T => Assert.Equal(("Win32", 13u), (T.Source, T.Code)));

            Device = new HwTpm();
            Tpm.AddNvCertificates(Device,
            [
                new(0x01C00002, Rom.Concat(new byte[] { 1, 2, 3 }).ToArray()),
                new(0x01C00100, Chain.Take(Rom.Length + 10).ToArray()),
            ]);

            Assert.Equal(["CN=ROM CA", "CN=ROM CA"], Device.Certificates.Select(T => T.Subject));
            Assert.Equal(["NV/0x01C00002/Certificate", "NV/0x01C00100/Certificate"], Device.Errors.Select(T => T.Operation));
        }
    }
}
