#include "Internal.hpp"

#include <algorithm>
#include <cstring>

namespace HardwareIds::Detail
{
    //
    // Definitions of nvml.h (NVML), and of nvapi.h and nvapi_interface.h (NVAPI SDK). Both libraries are optional, since
    // they come with the NVIDIA driver, and are loaded at runtime from the system directory only.
    //

    static constexpr std::wstring_view NvidiaInstanceIdPrefix = L"PCI\\VEN_10DE&";

    static constexpr int NVML_SUCCESS_ = 0;
    static constexpr unsigned int NVML_DEVICE_UUID_V2_BUFFER_SIZE_ = 96;
    static constexpr unsigned int NVML_DEVICE_SERIAL_BUFFER_SIZE_ = 30;
    static constexpr std::size_t NVML_PCI_INFO_SIZE_ = 68;           // nvmlPciInfo_t.
    static constexpr std::size_t NVML_PCI_INFO_DOMAIN_OFFSET_ = 16;
    static constexpr std::size_t NVML_PCI_INFO_BUS_OFFSET_ = 20;
    static constexpr std::size_t NVML_PCI_INFO_DEVICE_OFFSET_ = 24;

    static constexpr int NVAPI_OK_ = 0;
    static constexpr std::uint32_t NVAPI_MAX_PHYSICAL_GPUS_ = 64;
    static constexpr unsigned int NVAPI_INITIALIZE_ID_ = 0x0150E828;
    static constexpr unsigned int NVAPI_UNLOAD_ID_ = 0xD22BDD7E;
    static constexpr unsigned int NVAPI_ENUM_PHYSICAL_GPUS_ID_ = 0xE5AC921F;
    static constexpr unsigned int NVAPI_GPU_GET_BUS_ID_ID_ = 0x1BE0B8E5;
    static constexpr unsigned int NVAPI_GPU_GET_BOARD_INFO_ID_ = 0x22D54523;
    static constexpr std::size_t NV_BOARD_INFO_SIZE_ = 4 + 16;       // NV_BOARD_INFO_V1: version, BoardNum[16].
    static constexpr std::uint32_t NV_BOARD_INFO_VER1_ = static_cast<std::uint32_t>(NV_BOARD_INFO_SIZE_) | (1u << 16);

    bool IsNvidiaInstanceId(std::wstring_view InInstanceId)
    {
        return InInstanceId.size() >= NvidiaInstanceIdPrefix.size() && EqualsIgnoreCase(InInstanceId.substr(0, NvidiaInstanceIdPrefix.size()), NvidiaInstanceIdPrefix);
    }

    const NvidiaGpu* FindNvidiaGpu(const std::vector<NvidiaGpu>& InGpus, std::uint32_t InBusNumber, std::uint32_t InDevice)
    {
        auto Bus = InBusNumber & 0xFF;
        auto Segment = InBusNumber >> 8;
        const NvidiaGpu* Result = nullptr;
        std::size_t Matches = 0;

        for (const auto& Gpu : InGpus)
        {
            if (Gpu.Bus == Bus && (!Gpu.Device || *Gpu.Device == InDevice) && (Segment == 0 || !Gpu.Domain || *Gpu.Domain == Segment))
            {
                Result = &Gpu;
                Matches++;
            }
        }

        return Matches == 1 ? Result : nullptr;
    }

    void MergeNvidiaBoardSerials(std::vector<NvidiaGpu>& InGpus, const std::vector<NvidiaGpu>& InBoardSerials)
    {
        for (const auto& BoardSerial : InBoardSerials)
        {
            std::size_t Candidate = 0;
            std::size_t Candidates = 0;

            for (std::size_t I = 0; I < InGpus.size(); I++)
            {
                if (InGpus[I].Bus == BoardSerial.Bus)
                {
                    Candidate = I;
                    Candidates++;
                }
            }

            if (Candidates == 0)
                InGpus.push_back(BoardSerial);
            else if (Candidates == 1 && !InGpus[Candidate].SerialNumber)
                InGpus[Candidate].SerialNumber = BoardSerial.SerialNumber;
        }
    }

    NullableString DecodeNvidiaString(ByteSpan InBuffer)
    {
        auto End = std::find(InBuffer.begin(), InBuffer.end(), std::uint8_t{ 0 });
        auto Value = TrimCharacters(DecodeAscii(InBuffer.first(static_cast<std::size_t>(End - InBuffer.begin()))), L" ");
        return Value.empty() ? NullableString{} : NullableString{ Value };
    }

    NullableString FormatNvidiaBoardSerial(ByteSpan InBoardNumber)
    {
        auto IsFilledWith = [&](std::uint8_t InByte) { return std::all_of(InBoardNumber.begin(), InBoardNumber.end(), [&](std::uint8_t InValue) { return InValue == InByte; }); };

        if (IsFilledWith(0x00) || IsFilledWith(0xFF))
            return std::nullopt;

        auto End = std::find(InBoardNumber.begin(), InBoardNumber.end(), std::uint8_t{ 0 });
        auto Length = static_cast<std::size_t>(End - InBoardNumber.begin());
        auto IsPrintable = std::all_of(InBoardNumber.begin(), End, [](std::uint8_t InValue) { return InValue >= 0x20 && InValue <= 0x7E; });
        auto IsPadded = std::all_of(End, InBoardNumber.end(), [](std::uint8_t InValue) { return InValue == 0; });

        if (Length > 0 && IsPrintable && IsPadded)
        {
            auto Text = TrimCharacters(DecodeAscii(InBoardNumber.first(Length)), L" ");

            if (!Text.empty())
                return Text;
        }

        return FormatHex(InBoardNumber);
    }

    static std::vector<NvidiaGpu> GetNvmlGpus()
    {
        using InitFn = int (__cdecl*)();
        using ShutdownFn = int (__cdecl*)();
        using GetCountFn = int (__cdecl*)(unsigned int*);
        using GetHandleFn = int (__cdecl*)(unsigned int, void**);
        using GetPciInfoFn = int (__cdecl*)(void*, std::uint8_t*);
        using GetStringFn = int (__cdecl*)(void*, char*, unsigned int);

        std::vector<NvidiaGpu> Result;
        auto Module = LoadLibraryExW(L"nvml.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);

        if (Module == nullptr)
            return Result;

        auto Init = reinterpret_cast<InitFn>(GetProcAddress(Module, "nvmlInit_v2"));
        auto Shutdown = reinterpret_cast<ShutdownFn>(GetProcAddress(Module, "nvmlShutdown"));
        auto GetCount = reinterpret_cast<GetCountFn>(GetProcAddress(Module, "nvmlDeviceGetCount_v2"));
        auto GetHandle = reinterpret_cast<GetHandleFn>(GetProcAddress(Module, "nvmlDeviceGetHandleByIndex_v2"));
        auto GetPciInfo = reinterpret_cast<GetPciInfoFn>(GetProcAddress(Module, "nvmlDeviceGetPciInfo_v3"));
        auto GetUuid = reinterpret_cast<GetStringFn>(GetProcAddress(Module, "nvmlDeviceGetUUID"));
        auto GetSerial = reinterpret_cast<GetStringFn>(GetProcAddress(Module, "nvmlDeviceGetSerial"));
        auto Unload = true;

        auto ReadString = [](GetStringFn InFunction, void* InDevice, unsigned int InSize) -> NullableString
        {
            Bytes Buffer(InSize);
            return InFunction(InDevice, reinterpret_cast<char*>(Buffer.data()), InSize) == NVML_SUCCESS_ ? DecodeNvidiaString(Buffer) : NullableString{};
        };

        if (Init && Shutdown && GetCount && GetHandle && GetPciInfo && GetUuid && GetSerial && Init() == NVML_SUCCESS_)
        {
            unsigned int Count = 0;

            if (GetCount(&Count) == NVML_SUCCESS_)
            {
                for (unsigned int I = 0; I < Count; I++)
                {
                    void* Device = nullptr;
                    Bytes PciInfo(NVML_PCI_INFO_SIZE_);

                    if (GetHandle(I, &Device) != NVML_SUCCESS_ || GetPciInfo(Device, PciInfo.data()) != NVML_SUCCESS_)
                        continue;

                    auto ReadUInt32 = [&](std::size_t InOffset)
                    {
                        std::uint32_t Value;
                        std::memcpy(&Value, PciInfo.data() + InOffset, sizeof(Value));
                        return Value;
                    };

                    NvidiaGpu Gpu;
                    Gpu.Domain = ReadUInt32(NVML_PCI_INFO_DOMAIN_OFFSET_);
                    Gpu.Bus = ReadUInt32(NVML_PCI_INFO_BUS_OFFSET_);
                    Gpu.Device = ReadUInt32(NVML_PCI_INFO_DEVICE_OFFSET_);
                    Gpu.Uuid = ReadString(GetUuid, Device, NVML_DEVICE_UUID_V2_BUFFER_SIZE_);
                    Gpu.SerialNumber = ReadString(GetSerial, Device, NVML_DEVICE_SERIAL_BUFFER_SIZE_);
                    Result.push_back(std::move(Gpu));
                }
            }

            Unload = Shutdown() == NVML_SUCCESS_;
        }

        //
        // A library that refused to shut down may still run threads of its own: it stays loaded.
        //

        if (Unload)
            FreeLibrary(Module);

        return Result;
    }

    static std::vector<NvidiaGpu> GetNvapiBoardSerials()
    {
        using QueryInterfaceFn = void* (__cdecl*)(unsigned int);
        using InitializeFn = int (__cdecl*)();
        using UnloadFn = int (__cdecl*)();
        using EnumPhysicalGpusFn = int (__cdecl*)(void**, std::uint32_t*);
        using GetBusIdFn = int (__cdecl*)(void*, std::uint32_t*);
        using GetBoardInfoFn = int (__cdecl*)(void*, std::uint8_t*);

        std::vector<NvidiaGpu> Result;

    #ifdef _WIN64
        auto Module = LoadLibraryExW(L"nvapi64.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    #else
        auto Module = LoadLibraryExW(L"nvapi.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    #endif

        if (Module == nullptr)
            return Result;

        //
        // NVAPI exports a single function, which returns the others by their identifier (nvapi_interface.h of the NVAPI SDK).
        //

        auto QueryInterface = reinterpret_cast<QueryInterfaceFn>(GetProcAddress(Module, "nvapi_QueryInterface"));
        auto Unload = true;

        if (QueryInterface)
        {
            auto Initialize = reinterpret_cast<InitializeFn>(QueryInterface(NVAPI_INITIALIZE_ID_));
            auto NvUnload = reinterpret_cast<UnloadFn>(QueryInterface(NVAPI_UNLOAD_ID_));
            auto EnumPhysicalGpus = reinterpret_cast<EnumPhysicalGpusFn>(QueryInterface(NVAPI_ENUM_PHYSICAL_GPUS_ID_));
            auto GetBusId = reinterpret_cast<GetBusIdFn>(QueryInterface(NVAPI_GPU_GET_BUS_ID_ID_));
            auto GetBoardInfo = reinterpret_cast<GetBoardInfoFn>(QueryInterface(NVAPI_GPU_GET_BOARD_INFO_ID_));

            if (Initialize && NvUnload && EnumPhysicalGpus && GetBusId && GetBoardInfo && Initialize() == NVAPI_OK_)
            {
                void* Handles[NVAPI_MAX_PHYSICAL_GPUS_] = {};
                std::uint32_t Count = 0;

                if (EnumPhysicalGpus(Handles, &Count) == NVAPI_OK_)
                {
                    for (std::uint32_t I = 0; I < (std::min)(Count, NVAPI_MAX_PHYSICAL_GPUS_); I++)
                    {
                        std::uint32_t Bus = 0;
                        Bytes BoardInfo(NV_BOARD_INFO_SIZE_);
                        std::memcpy(BoardInfo.data(), &NV_BOARD_INFO_VER1_, sizeof(NV_BOARD_INFO_VER1_));

                        if (GetBusId(Handles[I], &Bus) != NVAPI_OK_ || GetBoardInfo(Handles[I], BoardInfo.data()) != NVAPI_OK_)
                            continue;

                        if (auto SerialNumber = FormatNvidiaBoardSerial(ByteSpan(BoardInfo).subspan(4)))
                        {
                            NvidiaGpu Gpu;
                            Gpu.Bus = Bus;
                            Gpu.SerialNumber = std::move(SerialNumber);
                            Result.push_back(std::move(Gpu));
                        }
                    }
                }

                Unload = NvUnload() == NVAPI_OK_;
            }
        }

        if (Unload)
            FreeLibrary(Module);

        return Result;
    }

    std::vector<NvidiaGpu> GetNvidiaGpus()
    {
        auto Gpus = GetNvmlGpus();

        if (Gpus.empty() || std::any_of(Gpus.begin(), Gpus.end(), [](const NvidiaGpu& InGpu) { return !InGpu.SerialNumber; }))
            MergeNvidiaBoardSerials(Gpus, GetNvapiBoardSerials());

        return Gpus;
    }
}
