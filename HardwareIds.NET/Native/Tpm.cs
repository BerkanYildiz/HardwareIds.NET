namespace HardwareIds.NET.Native
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;

    using global::HardwareIds.NET.Structures.Components;

    [StructLayout(LayoutKind.Sequential)]
    internal struct TPM_DEVICE_INFO
    {
        public uint structVersion;
        public uint tpmVersion;
        public uint tpmInterfaceType;
        public uint tpmImpRevision;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TBS_CONTEXT_PARAMS2
    {
        public uint version;
        public uint flags;
    }

    /// <summary>
    /// Read-only TBS commands and bounded TPM 2.0 capability decoding.
    /// </summary>
    internal static partial class Tpm
    {
        internal static readonly SemaphoreSlim QueryLock = new(1, 1);
        internal const uint TBS_E_TPM_NOT_FOUND = 0x8028400F;
        private const uint TPM_CAP_ALGS = 0;
        private const uint TPM_CAP_HANDLES = 1;
        private const uint TPM_CAP_PCRS = 5;
        private const uint TPM_CAP_TPM_PROPERTIES = 6;
        private const uint TPM_CC_GetCapability = 0x17A;
        private const uint TPM_CC_NV_Read = 0x14E;
        private const uint TPM_CC_NV_ReadPublic = 0x169;
        private const uint TPM_RS_PW = 0x40000009;
        private const uint TPM_PT_NV_BUFFER_MAX = 0x12C;
        private const uint TPMA_NV_TPM_NT = 0x000000F0;
        private const uint TPMA_NV_AUTHREAD = 0x00040000;
        private const uint TPMA_NV_NO_DA = 0x02000000;
        private const uint TPMA_NV_READLOCKED = 0x10000000;
        private const uint TPMA_NV_WRITTEN = 0x20000000;
        internal const uint EkCertificateChainFirst = 0x01C00100;
        internal const uint EkCertificateChainLast = 0x01C001FF;

        /// <summary>
        /// EK certificate indices of the TCG EK Credential Profile: RSA 2048 and ECC P-256, then the high-range certificates.
        /// </summary>
        internal static readonly uint[] EkCertificateIndices = [0x01C00002, 0x01C0000A, 0x01C00012, 0x01C00014, 0x01C00016, 0x01C00018, 0x01C0001A, 0x01C0001C, 0x01C0001E];
        private const uint ERROR_INVALID_DATA = 13;
        private const uint ERROR_MORE_DATA = 234;
        private const uint ERROR_CANCELLED = 1223;

        /// <summary>
        /// Identifies transient TPM and provider responses that a read can safely retry.
        /// </summary>
        internal static bool IsTransient(uint InStatus)
        {
            return InStatus == 0x908 || InStatus == 0x909 || InStatus == 0x90A || InStatus == 0x922 ||
                   InStatus == 0x80280908 || InStatus == 0x80280909 || InStatus == 0x8028090A || InStatus == 0x80280922 ||
                   InStatus == 0x80090030 || InStatus == 0x80284009 || InStatus == 0x8028400A;
        }

        /// <summary>
        /// Retries a transient read at most three times, leaving permanent failures intact.
        /// </summary>
        internal static uint RetryRead(Func<uint> InRead, CancellationToken InCancellationToken = default)
        {
            if (InCancellationToken.IsCancellationRequested)
                return ERROR_CANCELLED;

            var Status = InRead();

            for (var Retry = 0; Retry < 3 && IsTransient(Status) && !InCancellationToken.IsCancellationRequested; Retry++)
            {
                if (InCancellationToken.WaitHandle.WaitOne(25 * (Retry + 1)))
                    break;

                Status = InRead();
            }

            return Status;
        }

        [DllImport("tbs.dll")]
        internal static extern uint Tbsi_GetDeviceInfo(uint InSize, out TPM_DEVICE_INFO OutInfo);

        [DllImport("tbs.dll")]
        private static extern uint Tbsi_Context_Create(ref TBS_CONTEXT_PARAMS2 InParams, out IntPtr OutContext);

        [DllImport("tbs.dll")]
        private static extern uint Tbsip_Context_Close(IntPtr InContext);

        [DllImport("tbs.dll")]
        private static extern uint Tbsip_Submit_Command(IntPtr InContext, uint InLocality, uint InPriority, byte[] InCommand, uint InCommandSize, [Out] byte[] OutResponse, ref uint InOutResponseSize);

        /// <summary>
        /// Records an unavailable query without discarding other information.
        /// </summary>
        internal static void AddError(HwTpm InTpm, string InOperation, string InSource, uint InCode)
        {
            InTpm.Errors.Add(new HwTpmError { Operation = InOperation, Source = InSource, Code = InCode });
        }

        /// <summary>
        /// Builds an unauthenticated TPM2_GetCapability request.
        /// </summary>
        internal static byte[] BuildCapabilityCommand(uint InCapability, uint InProperty, uint InCount)
        {
            var Command = new byte[22];
            Command[0] = 0x80;
            Command[1] = 0x01;
            WriteBigEndian(Command, 2, (uint) Command.Length);
            WriteBigEndian(Command, 6, TPM_CC_GetCapability);
            WriteBigEndian(Command, 10, InCapability);
            WriteBigEndian(Command, 14, InProperty);
            WriteBigEndian(Command, 18, InCount);
            return Command;
        }

        /// <summary>
        /// Writes a 32-bit TPM wire value.
        /// </summary>
        private static void WriteBigEndian(byte[] InBuffer, int InOffset, uint InValue)
        {
            for (var I = 0; I < 4; I++)
                InBuffer[InOffset + I] = (byte) (InValue >> (24 - I * 8));
        }

        /// <summary>
        /// Reads a previously bounds-checked TPM wire value.
        /// </summary>
        private static uint ReadBigEndian(byte[] InBuffer, int InOffset, int InSize = 4)
        {
            uint Value = 0;

            for (var I = 0; I < InSize; I++)
                Value = (Value << 8) | InBuffer[InOffset + I];

            return Value;
        }

        /// <summary>
        /// Validates a complete capability page before publishing any entries.
        /// </summary>
        internal static bool ParseCapability(byte[] InResponse, uint InCapability, uint InStart, HwTpm InTpm, out bool OutMore, out uint OutNext)
        {
            OutMore = false;
            OutNext = InStart;

            if (InResponse.Length < 19 || ReadBigEndian(InResponse, 0, 2) != 0x8001 ||
                ReadBigEndian(InResponse, 2) != InResponse.Length || ReadBigEndian(InResponse, 6) != 0 ||
                InResponse[10] > 1 || ReadBigEndian(InResponse, 11) != InCapability)
                return false;

            var Count = ReadBigEndian(InResponse, 15);
            var Offset = 19;
            uint Previous = 0;
            var Properties = new List<HwTpmProperty>();
            var Algorithms = new List<HwTpmAlgorithm>();
            var Banks = new List<HwTpmPcrBank>();

            if (Count > 64 || (Count == 0 && InResponse[10] != 0) ||
                (InCapability == TPM_CAP_PCRS && (InStart != 0 || InResponse[10] != 0)) ||
                (InCapability != TPM_CAP_ALGS && InCapability != TPM_CAP_PCRS && InCapability != TPM_CAP_TPM_PROPERTIES))
                return false;

            for (uint I = 0; I < Count; I++)
            {
                var Size = InCapability == TPM_CAP_TPM_PROPERTIES ? 8 : InCapability == TPM_CAP_ALGS ? 6 : 3;

                if (InResponse.Length - Offset < Size)
                    return false;

                var Id = ReadBigEndian(InResponse, Offset, InCapability == TPM_CAP_TPM_PROPERTIES ? 4 : 2);

                if (Id == uint.MaxValue || (InCapability != TPM_CAP_PCRS && (Id < InStart || (I != 0 && Id <= Previous))) ||
                    (InCapability == TPM_CAP_TPM_PROPERTIES && (Id >> 8) != (InStart >> 8)))
                    return false;

                if (InCapability == TPM_CAP_TPM_PROPERTIES)
                {
                    Properties.Add(new HwTpmProperty { Property = Id, Value = ReadBigEndian(InResponse, Offset + 4) });
                }
                else if (InCapability == TPM_CAP_ALGS)
                {
                    Algorithms.Add(new HwTpmAlgorithm { Algorithm = Id, Attributes = ReadBigEndian(InResponse, Offset + 2) });
                }
                else
                {
                    var SelectionSize = InResponse[Offset + 2];
                    Size += SelectionSize;

                    if (SelectionSize == 0 || InResponse.Length - Offset < Size || Banks.Any(T => T.Algorithm == Id))
                        return false;

                    Banks.Add(new HwTpmPcrBank { Algorithm = Id, Selection = BitConverter.ToString(InResponse, Offset + 3, SelectionSize).Replace("-", "") });
                }

                Previous = Id;
                Offset += Size;
            }

            if (Offset != InResponse.Length)
                return false;

            InTpm.Properties.AddRange(Properties);
            InTpm.Algorithms.AddRange(Algorithms);
            InTpm.PcrBanks.AddRange(Banks);
            OutMore = InResponse[10] != 0;
            OutNext = Count == 0 ? InStart : Previous + 1;
            return true;
        }

        /// <summary>
        /// Reads fixed properties, variable state, algorithms and allocated PCR banks and, with the public material, the EK certificates stored in NV.
        /// </summary>
        internal static void ReadCapabilities(HwTpm InTpm, bool InPublicMaterial, CancellationToken InCancellationToken)
        {
            var Parameters = new TBS_CONTEXT_PARAMS2 { version = 2, flags = 4 };
            var Context = IntPtr.Zero;
            var Status = RetryRead(() => Tbsi_Context_Create(ref Parameters, out Context), InCancellationToken);

            if (Status != 0)
            {
                if (!InCancellationToken.IsCancellationRequested)
                    AddError(InTpm, "Tbsi_Context_Create", "TBS", Status);
                return;
            }

            try
            {
                ReadCapability(Context, TPM_CAP_TPM_PROPERTIES, 0x100, 0x200, InTpm, InCancellationToken);
                ReadCapability(Context, TPM_CAP_TPM_PROPERTIES, 0x200, 0x300, InTpm, InCancellationToken);
                ReadCapability(Context, TPM_CAP_ALGS, 0, 0x10000, InTpm, InCancellationToken);
                ReadCapability(Context, TPM_CAP_PCRS, 0, 0x10000, InTpm, InCancellationToken);
                ApplyProperties(InTpm);

                if (InPublicMaterial)
                    ReadNvCertificates(Context, InTpm, InCancellationToken);
            }
            finally
            {
                Tbsip_Context_Close(Context);
            }
        }

        /// <summary>
        /// Follows capability pagination with strict response and progress bounds.
        /// </summary>
        private static void ReadCapability(IntPtr InContext, uint InCapability, uint InStart, uint InEnd, HwTpm InTpm, CancellationToken InCancellationToken)
        {
            var Operation = "TPM2_GetCapability/" + InCapability + "/" + InStart;

            for (var Page = 0; Page < 16 && !InCancellationToken.IsCancellationRequested; Page++)
            {
                var Command = BuildCapabilityCommand(InCapability, InStart, Math.Min(64u, InEnd - InStart));
                var Status = Submit(InContext, Command, 0x8001, out var Response, out var Source, InCancellationToken);

                if (Status != 0)
                {
                    if (!InCancellationToken.IsCancellationRequested)
                        AddError(InTpm, Operation, Source, Status);
                    return;
                }

                if (InCancellationToken.IsCancellationRequested)
                    return;

                if (!ParseCapability(Response, InCapability, InStart, InTpm, out var More, out var Next))
                {
                    AddError(InTpm, Operation, "Win32", ERROR_INVALID_DATA);
                    return;
                }

                if (!More || Next >= InEnd)
                    return;

                InStart = Next;
            }

            if (!InCancellationToken.IsCancellationRequested)
                AddError(InTpm, Operation, "Win32", ERROR_MORE_DATA);
        }

        /// <summary>
        /// Submits one command, separating TBS, transport and TPM failures; a success must carry the expected tag.
        /// </summary>
        private static uint Submit(IntPtr InContext, byte[] InCommand, uint InTag, out byte[] OutResponse, out string OutSource, CancellationToken InCancellationToken)
        {
            var Response = new byte[65536];
            var Size = (uint) Response.Length;
            var Source = "TBS";
            var Status = RetryRead(() =>
            {
                Size = (uint) Response.Length;
                Source = "TBS";
                var Result = Tbsip_Submit_Command(InContext, 0, 200, InCommand, (uint) InCommand.Length, Response, ref Size);

                if (Result != 0)
                    return Result;

                Source = "Win32";

                if (Size < 10 || Size > Response.Length || ReadBigEndian(Response, 2) != Size)
                    return ERROR_INVALID_DATA;

                var Code = ReadBigEndian(Response, 6);

                if (Code == 0 ? ReadBigEndian(Response, 0, 2) != InTag : ReadBigEndian(Response, 0, 2) != 0x8001 || Size != 10)
                    return ERROR_INVALID_DATA;

                Source = "TPM";
                return Code;
            }, InCancellationToken);

            Array.Resize(ref Response, Status == 0 ? (int) Size : 0);
            OutResponse = Response;
            OutSource = Source;
            return Status;
        }

        /// <summary>
        /// Builds an unauthenticated TPM2_NV_ReadPublic request.
        /// </summary>
        internal static byte[] BuildNvReadPublicCommand(uint InIndex)
        {
            var Command = new byte[14];
            Command[0] = 0x80;
            Command[1] = 0x01;
            WriteBigEndian(Command, 2, (uint) Command.Length);
            WriteBigEndian(Command, 6, TPM_CC_NV_ReadPublic);
            WriteBigEndian(Command, 10, InIndex);
            return Command;
        }

        /// <summary>
        /// Builds a TPM2_NV_Read request authorized by the index itself with an empty password.
        /// </summary>
        internal static byte[] BuildNvReadCommand(uint InIndex, uint InSize, uint InOffset)
        {
            var Command = new byte[35];
            Command[0] = 0x80;
            Command[1] = 0x02;
            WriteBigEndian(Command, 2, (uint) Command.Length);
            WriteBigEndian(Command, 6, TPM_CC_NV_Read);
            WriteBigEndian(Command, 10, InIndex);
            WriteBigEndian(Command, 14, InIndex);
            WriteBigEndian(Command, 18, 9);
            WriteBigEndian(Command, 22, TPM_RS_PW);
            Command[31] = (byte) (InSize >> 8);
            Command[32] = (byte) InSize;
            Command[33] = (byte) (InOffset >> 8);
            Command[34] = (byte) InOffset;
            return Command;
        }

        /// <summary>
        /// Validates a complete TPM_CAP_HANDLES page before publishing any handle.
        /// </summary>
        internal static bool ParseHandles(byte[] InResponse, uint InStart, List<uint> OutHandles, out bool OutMore, out uint OutNext)
        {
            OutMore = false;
            OutNext = InStart;

            if (InResponse.Length < 19 || ReadBigEndian(InResponse, 0, 2) != 0x8001 ||
                ReadBigEndian(InResponse, 2) != InResponse.Length || ReadBigEndian(InResponse, 6) != 0 ||
                InResponse[10] > 1 || ReadBigEndian(InResponse, 11) != TPM_CAP_HANDLES)
                return false;

            var Count = ReadBigEndian(InResponse, 15);

            if (Count > 64 || (Count == 0 && InResponse[10] != 0) || InResponse.Length != 19 + Count * 4)
                return false;

            var Handles = new List<uint>();
            uint Previous = 0;

            for (var I = 0; I < Count; I++)
            {
                var Handle = ReadBigEndian(InResponse, 19 + I * 4);

                if (Handle < InStart || (I != 0 && Handle <= Previous) || (Handle >> 24) != (InStart >> 24))
                    return false;

                Handles.Add(Handle);
                Previous = Handle;
            }

            OutHandles.AddRange(Handles);
            OutMore = InResponse[10] != 0;
            OutNext = Count == 0 ? InStart : Previous + 1;
            return true;
        }

        /// <summary>
        /// Validates a TPM2_NV_ReadPublic reply for the requested index and returns its attributes and data size.
        /// </summary>
        internal static bool ParseNvPublic(byte[] InResponse, uint InIndex, out uint OutAttributes, out uint OutSize)
        {
            OutAttributes = 0;
            OutSize = 0;

            if (InResponse.Length < 28 || ReadBigEndian(InResponse, 0, 2) != 0x8001 ||
                ReadBigEndian(InResponse, 2) != InResponse.Length || ReadBigEndian(InResponse, 6) != 0)
                return false;

            var PublicSize = (int) ReadBigEndian(InResponse, 10, 2);
            var PolicySize = (int) ReadBigEndian(InResponse, 22, 2);
            var NameOffset = 12 + PublicSize;

            if (PublicSize != 14 + PolicySize || NameOffset + 2 > InResponse.Length ||
                NameOffset + 2 + ReadBigEndian(InResponse, NameOffset, 2) != InResponse.Length || ReadBigEndian(InResponse, 12) != InIndex)
                return false;

            OutAttributes = ReadBigEndian(InResponse, 18);
            OutSize = ReadBigEndian(InResponse, 24 + PolicySize, 2);
            return true;
        }

        /// <summary>
        /// Allows an empty-password read only of a written, ordinary index that its own authorization opens and that dictionary-attack protection ignores, so a refusal cannot count toward lockout.
        /// </summary>
        internal static bool CanReadNvIndex(uint InAttributes)
        {
            return (InAttributes & TPMA_NV_TPM_NT) == 0 && (InAttributes & TPMA_NV_AUTHREAD) != 0 && (InAttributes & TPMA_NV_NO_DA) != 0 &&
                   (InAttributes & TPMA_NV_WRITTEN) != 0 && (InAttributes & TPMA_NV_READLOCKED) == 0;
        }

        /// <summary>
        /// Extracts the data of a password-session TPM2_NV_Read reply that returned exactly the requested size.
        /// </summary>
        internal static byte[]? ParseNvRead(byte[] InResponse, uint InSize)
        {
            if (InResponse.Length < 16 || ReadBigEndian(InResponse, 0, 2) != 0x8002 ||
                ReadBigEndian(InResponse, 2) != InResponse.Length || ReadBigEndian(InResponse, 6) != 0)
                return null;

            var ParameterSize = ReadBigEndian(InResponse, 10);

            if (ReadBigEndian(InResponse, 14, 2) != InSize || ParameterSize != 2 + InSize || 14 + ParameterSize > InResponse.Length)
                return null;

            var Data = new byte[InSize];
            Array.Copy(InResponse, 16, Data, 0, Data.Length);
            return Data;
        }

        /// <summary>
        /// Splits complete DER sequences off the start of a buffer and returns where the first incomplete or foreign element begins.
        /// </summary>
        internal static int SplitDerSequences(byte[] InData, int InOffset, List<byte[]> OutItems)
        {
            while (InData.Length - InOffset >= 2 && InData[InOffset] == 0x30)
            {
                var Header = 2;
                long Length = InData[InOffset + 1];

                if (Length >= 0x80)
                {
                    var Count = (int) (Length & 0x7F);

                    if (Count == 0 || Count > 4 || Count > InData.Length - InOffset - 2)
                        break;

                    Length = ReadBigEndian(InData, InOffset + 2, Count);
                    Header += Count;
                }

                if (Length > InData.Length - InOffset - Header)
                    break;

                var Item = new byte[Header + Length];
                Array.Copy(InData, InOffset, Item, 0, Item.Length);
                OutItems.Add(Item);
                InOffset += Item.Length;
            }

            return InOffset;
        }

        /// <summary>
        /// Checks that the rest of an NV buffer holds only erased or zeroed bytes.
        /// </summary>
        internal static bool IsNvPadding(byte[] InData, int InOffset)
        {
            for (var I = InOffset; I < InData.Length; I++)
                if (InData[I] != 0x00 && InData[I] != 0xFF)
                    return false;

            return true;
        }

        /// <summary>
        /// Lists the defined NV indices from InStart up to, but excluding, InEnd.
        /// </summary>
        private static List<uint>? ReadNvHandles(IntPtr InContext, uint InStart, uint InEnd, HwTpm InTpm, CancellationToken InCancellationToken)
        {
            var Operation = "TPM2_GetCapability/" + TPM_CAP_HANDLES + "/" + InStart;
            var Handles = new List<uint>();

            for (var Page = 0; Page < 16 && !InCancellationToken.IsCancellationRequested; Page++)
            {
                var Status = Submit(InContext, BuildCapabilityCommand(TPM_CAP_HANDLES, InStart, Math.Min(64u, InEnd - InStart)), 0x8001, out var Response, out var Source, InCancellationToken);

                if (Status != 0)
                {
                    if (!InCancellationToken.IsCancellationRequested)
                        AddError(InTpm, Operation, Source, Status);
                    return null;
                }

                if (!ParseHandles(Response, InStart, Handles, out var More, out var Next))
                {
                    AddError(InTpm, Operation, "Win32", ERROR_INVALID_DATA);
                    return null;
                }

                if (!More || Next >= InEnd)
                    return Handles.Where(T => T < InEnd).ToList();

                InStart = Next;
            }

            if (!InCancellationToken.IsCancellationRequested)
                AddError(InTpm, Operation, "Win32", ERROR_MORE_DATA);

            return null;
        }

        /// <summary>
        /// Reads a whole NV index in chunks no larger than the TPM accepts, or nothing when it may not be read without a secret.
        /// </summary>
        private static byte[]? ReadNvIndex(IntPtr InContext, uint InIndex, uint InChunk, HwTpm InTpm, CancellationToken InCancellationToken)
        {
            var Name = "/0x" + InIndex.ToString("X8");
            var Status = Submit(InContext, BuildNvReadPublicCommand(InIndex), 0x8001, out var Response, out var Source, InCancellationToken);

            if (Status != 0)
            {
                if (!InCancellationToken.IsCancellationRequested)
                    AddError(InTpm, "TPM2_NV_ReadPublic" + Name, Source, Status);
                return null;
            }

            if (!ParseNvPublic(Response, InIndex, out var Attributes, out var Size))
            {
                AddError(InTpm, "TPM2_NV_ReadPublic" + Name, "Win32", ERROR_INVALID_DATA);
                return null;
            }

            if (!CanReadNvIndex(Attributes) || Size == 0)
                return null;

            var Data = new byte[Size];

            for (uint Offset = 0; Offset < Size;)
            {
                var Chunk = Math.Min(InChunk, Size - Offset);
                Status = Submit(InContext, BuildNvReadCommand(InIndex, Chunk, Offset), 0x8002, out Response, out Source, InCancellationToken);

                if (Status != 0)
                {
                    if (!InCancellationToken.IsCancellationRequested)
                        AddError(InTpm, "TPM2_NV_Read" + Name, Source, Status);
                    return null;
                }

                var Part = ParseNvRead(Response, Chunk);

                if (Part == null)
                {
                    AddError(InTpm, "TPM2_NV_Read" + Name, "Win32", ERROR_INVALID_DATA);
                    return null;
                }

                Part.CopyTo(Data, (int) Offset);
                Offset += Chunk;
            }

            return Data;
        }

        /// <summary>
        /// Decodes one certificate read from NV, labelled with the index it starts in.
        /// </summary>
        private static void AddNvCertificate(HwTpm InTpm, byte[] InDer, uint InIndex)
        {
            var Source = "NV/0x" + InIndex.ToString("X8");
            var Certificate = ParseCertificate(InDer, Source);

            if (Certificate != null)
                InTpm.Certificates.Add(Certificate);
            else
                AddError(InTpm, Source + "/Certificate", "Win32", ERROR_INVALID_DATA);
        }

        /// <summary>
        /// Reads the EK certificates and the EK certificate chain from their TCG NV indices.
        /// </summary>
        private static void ReadNvCertificates(IntPtr InContext, HwTpm InTpm, CancellationToken InCancellationToken)
        {
            var Handles = ReadNvHandles(InContext, EkCertificateIndices[0], EkCertificateChainLast + 1, InTpm, InCancellationToken);

            if (Handles == null)
                return;

            var Maximum = InTpm.Properties.FirstOrDefault(T => T.Property == TPM_PT_NV_BUFFER_MAX)?.Value;
            var Chunk = Maximum is uint Value && Value != 0 ? Math.Min(Value, 4096u) : 512u;
            var Contents = new List<KeyValuePair<uint, byte[]?>>();

            foreach (var Index in Handles)
            {
                if (InCancellationToken.IsCancellationRequested)
                    return;

                if ((Index >= EkCertificateChainFirst && Index <= EkCertificateChainLast) || Array.IndexOf(EkCertificateIndices, Index) >= 0)
                    Contents.Add(new KeyValuePair<uint, byte[]?>(Index, ReadNvIndex(InContext, Index, Chunk, InTpm, InCancellationToken)));
            }

            if (!InCancellationToken.IsCancellationRequested)
                AddNvCertificates(InTpm, Contents);
        }

        /// <summary>
        /// Decodes the certificates of EK certificate indices in ascending order, a null content being one that could not be read; a chain certificate may continue in the next index.
        /// </summary>
        internal static void AddNvCertificates(HwTpm InTpm, List<KeyValuePair<uint, byte[]?>> InContents)
        {
            var Pending = new byte[0];
            uint PendingIndex = 0;
            uint Previous = 0;

            foreach (var Content in InContents)
            {
                var Index = Content.Key;
                var Data = Content.Value;
                var IsChain = Index >= EkCertificateChainFirst && Index <= EkCertificateChainLast;

                if (Pending.Length != 0 && (!IsChain || Data == null || Index != Previous + 1))
                {
                    AddError(InTpm, "NV/0x" + PendingIndex.ToString("X8") + "/Certificate", "Win32", ERROR_INVALID_DATA);
                    Pending = new byte[0];
                }

                Previous = Index;

                if (Data == null)
                    continue;

                var Buffer = Data;

                if (Pending.Length != 0)
                {
                    Buffer = new byte[Pending.Length + Data.Length];
                    Pending.CopyTo(Buffer, 0);
                    Data.CopyTo(Buffer, Pending.Length);
                }

                var Items = new List<byte[]>();
                var End = SplitDerSequences(Buffer, 0, Items);
                var Offset = 0;

                foreach (var Item in Items)
                {
                    AddNvCertificate(InTpm, Item, Offset < Pending.Length ? PendingIndex : Index);
                    Offset += Item.Length;
                }

                var Start = End < Pending.Length ? PendingIndex : Index;

                if (IsNvPadding(Buffer, End))
                {
                    Pending = new byte[0];
                }
                else if (IsChain && Buffer[End] == 0x30)
                {
                    Pending = new byte[Buffer.Length - End];
                    Array.Copy(Buffer, End, Pending, 0, Pending.Length);
                    PendingIndex = Start;
                }
                else
                {
                    AddError(InTpm, "NV/0x" + Start.ToString("X8") + "/Certificate", "Win32", ERROR_INVALID_DATA);
                    Pending = new byte[0];
                }
            }

            if (Pending.Length != 0)
                AddError(InTpm, "NV/0x" + PendingIndex.ToString("X8") + "/Certificate", "Win32", ERROR_INVALID_DATA);
        }

        /// <summary>
        /// Converts a TCG four-character value to text.
        /// </summary>
        internal static string DecodeManufacturer(uint InValue)
        {
            var Bytes = new byte[4];
            WriteBigEndian(Bytes, 0, InValue);
            return Encoding.ASCII.GetString(Bytes).TrimEnd('\0', ' ');
        }

        /// <summary>
        /// Projects raw TPM properties into their named fields without inventing defaults.
        /// </summary>
        internal static void ApplyProperties(HwTpm InTpm)
        {
            uint? Get(uint InProperty) => InTpm.Properties.FirstOrDefault(T => T.Property == InProperty)?.Value;
            InTpm.Family = Get(0x100) is uint Family ? DecodeManufacturer(Family) : null;
            InTpm.SpecificationLevel = Get(0x101);
            InTpm.SpecificationRevision = Get(0x102);
            InTpm.SpecificationDayOfYear = Get(0x103);
            InTpm.SpecificationYear = Get(0x104);
            InTpm.ManufacturerId = Get(0x105);
            InTpm.Manufacturer = InTpm.ManufacturerId is uint Manufacturer ? DecodeManufacturer(Manufacturer) : null;

            var Vendor = new List<byte>();

            for (uint I = 0x106; I <= 0x109; I++)
            {
                if (Get(I) is not uint Word)
                    break;

                var Bytes = new byte[4];
                WriteBigEndian(Bytes, 0, Word);
                Vendor.AddRange(Bytes);
            }

            InTpm.VendorString = Vendor.Count == 0 ? null : Encoding.ASCII.GetString(Vendor.ToArray()).TrimEnd('\0', ' ');
            InTpm.FirmwareVersion1 = Get(0x10B);
            InTpm.FirmwareVersion2 = Get(0x10C);
            InTpm.PermanentFlags = Get(0x200);
            InTpm.StartupClearFlags = Get(0x201);
            InTpm.IsOwnerAuthSet = InTpm.PermanentFlags is uint Owner ? (Owner & 1) != 0 : null;
            InTpm.IsEndorsementAuthSet = InTpm.PermanentFlags is uint Endorsement ? (Endorsement & 2) != 0 : null;
            InTpm.IsLockoutAuthSet = InTpm.PermanentFlags is uint Lockout ? (Lockout & 4) != 0 : null;
            InTpm.IsInLockout = InTpm.PermanentFlags is uint State ? (State & 0x200) != 0 : null;
            InTpm.LockoutCounter = Get(0x20E);
            InTpm.MaxAuthFail = Get(0x20F);
            InTpm.LockoutInterval = Get(0x210);
            InTpm.LockoutRecovery = Get(0x211);
        }
    }
}
