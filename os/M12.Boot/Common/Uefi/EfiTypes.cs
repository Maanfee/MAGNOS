// The UEFI interface the Magnos EFI loader uses (UEFI 2.x specification), only
// what it uses. Every structure is laid out as the
// specification's C structure: Magnos's compiler lays a struct out
// sequentially with natural alignment (at most 8), as C does on x64 and
// AArch64 alike. A firmware function is a plain address (ulong) here: the
// loader calls it only through Efi.Call (the firmware's calling convention).
namespace M12.Boot.Uefi;

public static class EfiStatus
{
    public const ulong Success = 0;
    public const ulong LoadError = 0x8000000000000001UL;          // EFI_ERR(1)
    public const ulong InvalidParameter = 0x8000000000000002UL;   // EFI_ERR(2)
    public const ulong BufferTooSmall = 0x8000000000000005UL;     // EFI_ERR(5)
}

/// <summary>EFI_ALLOCATE_TYPE and EFI_MEMORY_TYPE values the loader uses.</summary>
public static class EfiAlloc
{
    public const uint AnyPages = 0;
    public const uint MaxAddress = 1;
    public const uint Address = 2;

    public const uint LoaderCode = 1;
    public const uint LoaderData = 2;
}

/// <summary>EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL (the start).</summary>
public struct EfiSimpleTextOutput
{
    public ulong Reset;
    public ulong OutputString;      // (this, CHAR16 *)
}

/// <summary>EFI_MEMORY_DESCRIPTOR (version 1; the firmware's stride is DescriptorSize).</summary>
public struct EfiMemoryDescriptor
{
    public uint Type;
    public uint Pad;
    public ulong PhysicalStart;
    public ulong VirtualStart;
    public ulong NumberOfPages;
    public ulong Attribute;
}

/// <summary>EFI_BOOT_SERVICES: every entry up to LocateProtocol, in order.</summary>
public struct EfiBootServices
{
    // EFI_TABLE_HEADER
    public ulong Signature;
    public uint Revision;
    public uint HeaderSize;
    public uint Crc32;
    public uint HeaderReserved;

    public ulong RaiseTpl, RestoreTpl;
    public ulong AllocatePages;      // (Type, MemoryType, Pages, *Memory)
    public ulong FreePages;          // (Memory, Pages)
    public ulong GetMemoryMap;       // (*Size, *Map, *Key, *DescSize, *DescVersion)
    public ulong AllocatePool, FreePool;
    public ulong CreateEvent, SetTimer, WaitForEvent, SignalEvent, CloseEvent, CheckEvent;
    public ulong InstallProtocolInterface, ReinstallProtocolInterface, UninstallProtocolInterface;
    public ulong HandleProtocol;     // (Handle, *Guid, **Interface)
    public ulong Reserved, RegisterProtocolNotify, LocateHandle, LocateDevicePath, InstallConfigurationTable;
    public ulong LoadImage, StartImage, Exit, UnloadImage;
    public ulong ExitBootServices;   // (ImageHandle, MapKey)
    public ulong GetNextMonotonicCount;
    public ulong Stall;              // (Microseconds)
    public ulong SetWatchdogTimer;   // (Timeout, Code, DataSize, *Data)
    public ulong ConnectController, DisconnectController, OpenProtocol, CloseProtocol, OpenProtocolInformation;
    public ulong ProtocolsPerHandle, LocateHandleBuffer;
    public ulong LocateProtocol;     // (*Guid, Registration, **Interface)
}

/// <summary>EFI_CONFIGURATION_TABLE: a GUID (16 bytes) and its table.</summary>
public struct EfiConfigurationTable
{
    public ulong GuidLow;
    public ulong GuidHigh;
    public ulong VendorTable;
}

/// <summary>EFI_SYSTEM_TABLE.</summary>
public struct EfiSystemTable
{
    // EFI_TABLE_HEADER
    public ulong Signature;
    public uint Revision;
    public uint HeaderSize;
    public uint Crc32;
    public uint HeaderReserved;

    public ulong FirmwareVendor;
    public uint FirmwareRevision;
    public ulong ConsoleInHandle;
    public ulong ConIn;
    public ulong ConsoleOutHandle;
    public ulong ConOut;             // EfiSimpleTextOutput *
    public ulong StandardErrorHandle;
    public ulong StdErr;
    public ulong RuntimeServices;
    public ulong BootServices;       // EfiBootServices *
    public ulong NumberOfTableEntries;
    public ulong ConfigurationTable; // EfiConfigurationTable *
}

/// <summary>EFI_LOADED_IMAGE_PROTOCOL.</summary>
public struct EfiLoadedImage
{
    public uint Revision;
    public ulong ParentHandle;
    public ulong SystemTable;
    public ulong DeviceHandle;
    public ulong FilePath;
    public ulong Reserved;
    public uint LoadOptionsSize;
    public ulong LoadOptions;
    public ulong ImageBase;
    public ulong ImageSize;
}

/// <summary>EFI_FILE_PROTOCOL.</summary>
public struct EfiFileProtocol
{
    public ulong Revision;
    public ulong Open;               // (this, **New, *Name, Mode, Attributes)
    public ulong Close;              // (this)
    public ulong Delete;
    public ulong Read;               // (this, *Size, *Buffer)
    public ulong Write, GetPosition, SetPosition;
    public ulong GetInfo;            // (this, *Guid, *Size, *Buffer)
}

/// <summary>EFI_SIMPLE_FILE_SYSTEM_PROTOCOL.</summary>
public struct EfiSimpleFileSystem
{
    public ulong Revision;
    public ulong OpenVolume;         // (this, **Root)
}

/// <summary>EFI_BLOCK_IO_MEDIA (the start).</summary>
public struct EfiBlockIoMedia
{
    public uint MediaId;
    public byte RemovableMedia, MediaPresent, LogicalPartition, ReadOnly, WriteCaching;
    public byte Pad0, Pad1, Pad2;
    public uint BlockSize;
    public uint IoAlign;
    public ulong LastBlock;
}

/// <summary>EFI_BLOCK_IO_PROTOCOL (the start).</summary>
public struct EfiBlockIo
{
    public ulong Revision;
    public ulong Media;              // EfiBlockIoMedia *
    public ulong Reset;
    public ulong ReadBlocks;         // (this, MediaId, Lba, BufferSize, *Buffer)
}

/// <summary>EFI_GRAPHICS_OUTPUT_MODE_INFORMATION.</summary>
public struct EfiGopModeInfo
{
    public uint Version;
    public uint HorizontalResolution;
    public uint VerticalResolution;
    public uint PixelFormat;
    public uint RedMask, GreenMask, BlueMask, ReservedMask;
    public uint PixelsPerScanLine;
}

/// <summary>EFI_GRAPHICS_OUTPUT_PROTOCOL_MODE.</summary>
public struct EfiGopMode
{
    public uint MaxMode;
    public uint Mode;
    public ulong Info;               // EfiGopModeInfo *
    public ulong SizeOfInfo;
    public ulong FrameBufferBase;
    public ulong FrameBufferSize;
}

/// <summary>EFI_GRAPHICS_OUTPUT_PROTOCOL.</summary>
public struct EfiGop
{
    public ulong QueryMode, SetMode, Blt;
    public ulong Mode;               // EfiGopMode *
}
