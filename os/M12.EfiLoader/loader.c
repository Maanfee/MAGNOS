/*
 * Magnos EFI loader - \EFI\BOOT\BOOTX64.EFI (2026-12-09, 1.2.0 step 3; the
 * only boot path since 2026-12-10: no BIOS, no GRUB).
 *
 * Loads Magnos on a UEFI computer and enters the kernel in 64-bit long mode
 * (its ELF entry, boot.asm _start) with its boot information in the Multiboot2
 * tag format (eax the Multiboot2 magic, rbx the information). What it does:
 *   1. the files from the volume it was started from (the EFI System
 *      Partition = the Magnos volume): the list is \BOOT\MAGNOS.CFG - its
 *      `kernel` line (the kernel and its command line) and its `module`
 *      lines in order (the module index is the service id); `#` comments;
 *   2. the kernel: an ELF64 whose PT_LOAD segments are placed at their
 *      physical addresses (AllocatePages AllocateAddress - a place the
 *      firmware uses is an error, said on the screen), the rest of each
 *      segment zeroed (the C# heap segment: all zero); loader CODE memory
 *      (a firmware that marks data memory no-execute still runs the entry);
 *   3. the modules: each in pages below 2 GiB (BOOT_LIMIT: the kernel keeps
 *      module and boot information addresses in 32-bit signed integers -
 *      Multiboot.cs; 4 GiB until the 2026-12-10 review; one page short of
 *      it, and each end checked - ModuleFits - since the second), allocated from the
 *      top (never the AP trampoline's low page); at most MAX_MODULES (the
 *      kernel's Multiboot.MaxModules);
 *   4. root=: the volume's FAT serial (its boot sector through Block I/O) for
 *      the command line's $bootvol (XXXX-XXXX) - a $bootvol whose serial
 *      cannot be read stops the boot (2026-12-10 review: else the block
 *      server would take the first USB disk with FAT32 as the root);
 *   5. the boot information: command line (1), loader name (2), modules (3),
 *      memory map (6, from the EFI map: conventional, boot services and
 *      loader memory available; ACPI reclaimable 3; ACPI NVS 4; unusable 5;
 *      the rest reserved - runtime services, MMIO ...), framebuffer (8, the
 *      GOP's current mode, its pixel format as RGB field positions; none if
 *      pitch x height is more than the GOP's FrameBufferSize, the masks
 *      overlap or are not contiguous), EFI
 *      system table (12), ACPI RSDP copy (15, else 14), end;
 *   6. ExitBootServices with the map's key (the map read again and the tag
 *      rebuilt if the key went stale - no allocation in between), then
 *      interrupts off and a jump to the kernel's entry - the firmware's long
 *      mode, page tables and stack as they are (the kernel's entry replaces
 *      them at once). 5-level paging on (CR4.LA57) is refused before: the
 *      kernel's page tables are 4-level, and long mode cannot leave it.
 * Errors before ExitBootServices: a line on the screen, 10 s, back to the
 * firmware (EFI_LOAD_ERROR). After it nothing can fail.
 *
 * Freestanding C (no libc, no gnu-efi headers): the UEFI structures below are
 * written from the UEFI 2.x specification, only what is used. Built by
 * build/build.sh: gcc -ffreestanding ... + ld -m i386pep --subsystem 10.
 */

#pragma GCC visibility push(hidden)   /* no GOT: every symbol is this image's own (PE has none) */

typedef unsigned char u8;
typedef unsigned short u16;
typedef unsigned int u32;
typedef unsigned long long u64;
typedef long long i64;
typedef u64 UINTN;
typedef u64 EFI_STATUS;
typedef void *EFI_HANDLE;
typedef u16 CHAR16;

#define EFIAPI __attribute__((ms_abi))
#define EFI_SUCCESS 0
#define EFI_ERR(x) (0x8000000000000000ULL | (x))
#define EFI_LOAD_ERROR EFI_ERR(1)
#define EFI_BUFFER_TOO_SMALL EFI_ERR(5)

/* the highest address (last byte) of what the kernel is handed: modules and
 * the boot information below 2 GiB (the kernel's int addresses). One page
 * short of 2 GiB (second 2026-12-10 review): a module's tag holds its END,
 * exclusive - a file filling the page just under 2 GiB would end at
 * 0x80000000, negative as the kernel's int, and the kernel stops the boot.
 * With this limit every end is at most 0x7FFFF000; ModuleFits checks it. */
#define BOOT_LIMIT 0x7FFFEFFFULL
#define BOOT_END_MAX 0x7FFFFFFFULL   /* the largest end (exclusive) the kernel takes */

/* 1 iff [at, at + size) ends where the kernel's 32-bit signed int holds it */
static int ModuleFits(u64 at, u64 size)
{
    return at <= BOOT_END_MAX && size <= BOOT_END_MAX - at;
}

typedef struct { u32 d1; u16 d2; u16 d3; u8 d4[8]; } EFI_GUID;

typedef struct {
    u64 Signature; u32 Revision; u32 HeaderSize; u32 CRC32; u32 Reserved;
} EFI_TABLE_HEADER;

typedef struct EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL {
    void *Reset;
    EFI_STATUS (EFIAPI *OutputString)(struct EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *, CHAR16 *);
} EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL;

typedef struct {
    u32 Type; u32 Pad; u64 PhysicalStart; u64 VirtualStart; u64 NumberOfPages; u64 Attribute;
} EFI_MEMORY_DESCRIPTOR;

enum { AllocateAnyPages = 0, AllocateMaxAddress = 1, AllocateAddress = 2 };
enum { EfiLoaderCode = 1, EfiLoaderData = 2 };

typedef struct {
    EFI_TABLE_HEADER Hdr;
    void *RaiseTPL, *RestoreTPL;
    EFI_STATUS (EFIAPI *AllocatePages)(u32 Type, u32 MemoryType, UINTN Pages, u64 *Memory);
    EFI_STATUS (EFIAPI *FreePages)(u64 Memory, UINTN Pages);
    EFI_STATUS (EFIAPI *GetMemoryMap)(UINTN *Size, EFI_MEMORY_DESCRIPTOR *Map, UINTN *Key, UINTN *DescSize, u32 *DescVersion);
    EFI_STATUS (EFIAPI *AllocatePool)(u32 PoolType, UINTN Size, void **Buffer);
    EFI_STATUS (EFIAPI *FreePool)(void *Buffer);
    void *CreateEvent, *SetTimer, *WaitForEvent, *SignalEvent, *CloseEvent, *CheckEvent;
    void *InstallProtocolInterface, *ReinstallProtocolInterface, *UninstallProtocolInterface;
    EFI_STATUS (EFIAPI *HandleProtocol)(EFI_HANDLE, EFI_GUID *, void **);
    void *Reserved, *RegisterProtocolNotify, *LocateHandle, *LocateDevicePath, *InstallConfigurationTable;
    void *LoadImage, *StartImage, *Exit, *UnloadImage;
    EFI_STATUS (EFIAPI *ExitBootServices)(EFI_HANDLE, UINTN MapKey);
    void *GetNextMonotonicCount;
    EFI_STATUS (EFIAPI *Stall)(UINTN Microseconds);
    EFI_STATUS (EFIAPI *SetWatchdogTimer)(UINTN Timeout, u64 Code, UINTN DataSize, CHAR16 *Data);
    void *ConnectController, *DisconnectController, *OpenProtocol, *CloseProtocol, *OpenProtocolInformation;
    void *ProtocolsPerHandle, *LocateHandleBuffer;
    EFI_STATUS (EFIAPI *LocateProtocol)(EFI_GUID *, void *Registration, void **Interface);
} EFI_BOOT_SERVICES;

typedef struct { EFI_GUID VendorGuid; void *VendorTable; } EFI_CONFIGURATION_TABLE;

typedef struct {
    EFI_TABLE_HEADER Hdr;
    CHAR16 *FirmwareVendor; u32 FirmwareRevision;
    EFI_HANDLE ConsoleInHandle; void *ConIn;
    EFI_HANDLE ConsoleOutHandle; EFI_SIMPLE_TEXT_OUTPUT_PROTOCOL *ConOut;
    EFI_HANDLE StandardErrorHandle; void *StdErr;
    void *RuntimeServices;
    EFI_BOOT_SERVICES *BootServices;
    UINTN NumberOfTableEntries;
    EFI_CONFIGURATION_TABLE *ConfigurationTable;
} EFI_SYSTEM_TABLE;

typedef struct {
    u32 Revision; EFI_HANDLE ParentHandle; EFI_SYSTEM_TABLE *SystemTable;
    EFI_HANDLE DeviceHandle; void *FilePath; void *Reserved;
    u32 LoadOptionsSize; void *LoadOptions; void *ImageBase; u64 ImageSize;
} EFI_LOADED_IMAGE_PROTOCOL;

typedef struct EFI_FILE_PROTOCOL {
    u64 Revision;
    EFI_STATUS (EFIAPI *Open)(struct EFI_FILE_PROTOCOL *, struct EFI_FILE_PROTOCOL **, CHAR16 *, u64 Mode, u64 Attr);
    EFI_STATUS (EFIAPI *Close)(struct EFI_FILE_PROTOCOL *);
    void *Delete;
    EFI_STATUS (EFIAPI *Read)(struct EFI_FILE_PROTOCOL *, UINTN *Size, void *Buffer);
    void *Write, *GetPosition, *SetPosition;
    EFI_STATUS (EFIAPI *GetInfo)(struct EFI_FILE_PROTOCOL *, EFI_GUID *, UINTN *Size, void *Buffer);
} EFI_FILE_PROTOCOL;

typedef struct {
    u64 Revision;
    EFI_STATUS (EFIAPI *OpenVolume)(void *, EFI_FILE_PROTOCOL **);
} EFI_SIMPLE_FILE_SYSTEM_PROTOCOL;

typedef struct {
    u32 MediaId; u8 RemovableMedia, MediaPresent, LogicalPartition, ReadOnly, WriteCaching;
    u8 pad[3]; u32 BlockSize; u32 IoAlign; u64 LastBlock;
} EFI_BLOCK_IO_MEDIA;

typedef struct {
    u64 Revision; EFI_BLOCK_IO_MEDIA *Media; void *Reset;
    EFI_STATUS (EFIAPI *ReadBlocks)(void *, u32 MediaId, u64 Lba, UINTN Size, void *Buffer);
} EFI_BLOCK_IO_PROTOCOL;

typedef struct {
    u32 Version; u32 HorizontalResolution; u32 VerticalResolution; u32 PixelFormat;
    u32 RedMask, GreenMask, BlueMask, ReservedMask; u32 PixelsPerScanLine;
} EFI_GOP_MODE_INFO;

typedef struct {
    u32 MaxMode; u32 Mode; EFI_GOP_MODE_INFO *Info; UINTN SizeOfInfo;
    u64 FrameBufferBase; UINTN FrameBufferSize;
} EFI_GOP_MODE;

typedef struct { void *QueryMode, *SetMode, *Blt; EFI_GOP_MODE *Mode; } EFI_GOP;

static EFI_GUID LoadedImageGuid = {0x5B1B31A1, 0x9562, 0x11D2, {0x8E, 0x3F, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B}};
static EFI_GUID SimpleFsGuid = {0x964E5B22, 0x6459, 0x11D2, {0x8E, 0x39, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B}};
static EFI_GUID FileInfoGuid = {0x09576E92, 0x6D3F, 0x11D2, {0x8E, 0x39, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B}};
static EFI_GUID BlockIoGuid = {0x964E5B21, 0x6459, 0x11D2, {0x8E, 0x39, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B}};
static EFI_GUID GopGuid = {0x9042A9DE, 0x23DC, 0x4A38, {0x96, 0xFB, 0x7A, 0xDE, 0xD0, 0x80, 0x51, 0x6A}};
static EFI_GUID Acpi20Guid = {0x8868E871, 0xE4F1, 0x11D3, {0xBC, 0x22, 0x00, 0x80, 0xC7, 0x3C, 0x88, 0x81}};
static EFI_GUID Acpi10Guid = {0xEB9D2D30, 0x2D88, 0x11D3, {0x9A, 0x16, 0x00, 0x90, 0x27, 0x3F, 0xC1, 0x4D}};

static EFI_SYSTEM_TABLE *ST;
static EFI_BOOT_SERVICES *BS;
static EFI_HANDLE Image;

/* the compiler may call these for copies and clears */
void *memcpy(void *d, const void *s, u64 n) { u8 *a = d; const u8 *b = s; while (n--) *a++ = *b++; return d; }
void *memset(void *d, int c, u64 n) { u8 *a = d; while (n--) *a++ = (u8)c; return d; }

static int GuidEq(EFI_GUID *a, EFI_GUID *b)
{
    const u8 *x = (const u8 *)a, *y = (const u8 *)b;
    for (int i = 0; i < 16; i++)
        if (x[i] != y[i])
            return 0;
    return 1;
}

/* --- the screen (before ExitBootServices only) --- */

static void Print(const char *s)
{
    CHAR16 buf[160];
    int n = 0;
    while (*s && n < 158) {
        if (*s == '\n')
            buf[n++] = '\r';
        buf[n++] = (CHAR16)(u8)*s++;
    }
    buf[n] = 0;
    ST->ConOut->OutputString(ST->ConOut, buf);
}

static void PrintHex(u64 v)
{
    char b[19];
    b[0] = '0'; b[1] = 'x';
    for (int i = 0; i < 16; i++)
        b[2 + i] = "0123456789ABCDEF"[(v >> (60 - 4 * i)) & 15];
    b[18] = 0;
    Print(b);
}

static EFI_STATUS Fail(const char *what, const char *detail, u64 code)
{
    Print("Magnos loader: ");
    Print(what);
    if (detail) { Print(" "); Print(detail); }
    Print(" (");
    PrintHex(code);
    Print(")\n");
    BS->Stall(10 * 1000 * 1000);
    return EFI_LOAD_ERROR;
}

/* --- files --- */

static EFI_FILE_PROTOCOL *Root;

/* path: "/A/B.ELF" (as in MAGNOS.CFG) -> "\A\B.ELF" */
static void ToEfiPath(const char *p, CHAR16 *out, int max)
{
    int n = 0;
    while (*p && n < max - 1) {
        char c = *p++;
        out[n++] = (CHAR16)(c == '/' ? '\\' : (u8)c);
    }
    out[n] = 0;
}

/* the whole file into pages (below 2 GiB - BOOT_LIMIT - from the top when below2g != 0):
 * its address and size, or 0 */
static u64 LoadFile(const char *path, u64 *size, int below2g, u32 memType)
{
    CHAR16 name[128];
    ToEfiPath(path, name, 128);
    EFI_FILE_PROTOCOL *f;
    EFI_STATUS st = Root->Open(Root, &f, name, 1 /* read */, 0);
    if (st != EFI_SUCCESS) {
        Fail("cannot open", path, st);
        return 0;
    }
    u8 info[512];
    UINTN isz = sizeof info;
    st = f->GetInfo(f, &FileInfoGuid, &isz, info);
    if (st != EFI_SUCCESS) {
        f->Close(f);
        Fail("cannot stat", path, st);
        return 0;
    }
    u64 fsize = *(u64 *)(info + 8);              /* EFI_FILE_INFO.FileSize */
    u64 pages = (fsize + 4095) / 4096;
    if (pages == 0)
        pages = 1;
    u64 at = BOOT_LIMIT;
    st = BS->AllocatePages(below2g ? AllocateMaxAddress : AllocateAnyPages, memType, pages, &at);
    if (st != EFI_SUCCESS) {
        f->Close(f);
        Fail("no memory for", path, st);
        return 0;
    }
    memset((void *)at, 0, pages * 4096);
    UINTN rd = fsize;
    st = f->Read(f, &rd, (void *)at);
    f->Close(f);
    if (st != EFI_SUCCESS || rd != fsize) {
        Fail("cannot read", path, st);
        return 0;
    }
    *size = fsize;
    return at;
}

/* --- \BOOT\MAGNOS.CFG: the kernel line and the module lines --- */

#define MAX_MODULES 16   /* = Multiboot.MaxModules (the kernel keeps no more; 32 until the 2026-12-10 review) */
static char kernelPath[128];
static char kernelArgs[256];
static char modPath[MAX_MODULES][128];
static int modCount;

static int StartsWith(const char *s, const char *w)
{
    while (*w)
        if (*s++ != *w++)
            return 0;
    return 1;
}

/* the word at s into out (spaces end it): the rest of the line after it */
static const char *Word(const char *s, const char *end, char *out, int max)
{
    while (s < end && (*s == ' ' || *s == '\t'))
        s++;
    int n = 0;
    while (s < end && *s != ' ' && *s != '\t' && n < max - 1)
        out[n++] = *s++;
    out[n] = 0;
    return s;
}

/* \BOOT\MAGNOS.CFG, one item a line (spaces and tabs before it skipped):
 *   kernel <path> <command line>   once (the command line: the rest of the line)
 *   module <path>                  each module in order (index = service id)
 *   # ...                          a comment; an empty line
 * Anything else, a second kernel line or more than MAX_MODULES modules: an
 * error (said with the line's start) - a mistyped line never boots silently
 * without its module. 1 = a kernel and at least one module. */
static const char *badLine;

static int ParseConfig(const char *cfg, u64 size)
{
    const char *p = cfg, *end = cfg + size;
    while (p < end) {
        const char *eol = p;
        while (eol < end && *eol != '\n' && *eol != '\r')
            eol++;
        const char *s = p;
        while (s < eol && (*s == ' ' || *s == '\t'))
            s++;
        if (s == eol || *s == '#') {
            /* empty or a comment */
        } else if (StartsWith(s, "kernel ") && !kernelPath[0]) {
            const char *r = Word(s + 6, eol, kernelPath, sizeof kernelPath);
            while (r < eol && (*r == ' ' || *r == '\t'))
                r++;
            int n = 0;
            while (r < eol && n < (int)sizeof kernelArgs - 1)
                kernelArgs[n++] = *r++;
            kernelArgs[n] = 0;
        } else if (StartsWith(s, "module ") && modCount < MAX_MODULES) {
            Word(s + 6, eol, modPath[modCount], sizeof modPath[0]);
            modCount++;
        } else {
            badLine = s;
            return 0;
        }
        p = eol;
        while (p < end && (*p == '\n' || *p == '\r'))
            p++;
    }
    return kernelPath[0] != 0 && modCount > 0;
}

/* --- the volume's FAT serial (root=) --- */

static u32 volSerial;
static int volSerialKnown;

static void ReadVolumeSerial(EFI_HANDLE dev)
{
    EFI_BLOCK_IO_PROTOCOL *bio;
    if (BS->HandleProtocol(dev, &BlockIoGuid, (void **)&bio) != EFI_SUCCESS)
        return;
    u32 bs = bio->Media->BlockSize;
    if (bs < 512 || bs > 4096)
        return;
    u64 at = 0xFFFFFFFFULL;
    if (BS->AllocatePages(AllocateMaxAddress, EfiLoaderData, 1, &at) != EFI_SUCCESS)
        return;
    u8 *b = (u8 *)at;
    if (bio->ReadBlocks(bio, bio->Media->MediaId, 0, bs, b) == EFI_SUCCESS && b[510] == 0x55 && b[511] == 0xAA) {
        if (StartsWith((const char *)b + 82, "FAT32   ")) {
            volSerial = b[67] | (b[68] << 8) | (b[69] << 16) | ((u32)b[70] << 24);
            volSerialKnown = 1;
        } else if (StartsWith((const char *)b + 54, "FAT")) {
            volSerial = b[39] | (b[40] << 8) | (b[41] << 16) | ((u32)b[42] << 24);
            volSerialKnown = 1;
        }
    }
    BS->FreePages(at, 1);
}

/* kernelArgs with $bootvol replaced by XXXX-XXXX (the FAT serial) */
static void BuildCmdLine(char *out, int max)
{
    const char *s = kernelArgs;
    int n = 0;
    while (*s && n < max - 10) {
        if (StartsWith(s, "$bootvol")) {
            s += 8;
            if (volSerialKnown) {
                for (int i = 7; i >= 0; i--) {
                    out[n++] = "0123456789ABCDEF"[(volSerial >> (4 * i)) & 15];
                    if (i == 4)
                        out[n++] = '-';
                }
            }
        } else
            out[n++] = *s++;
    }
    out[n] = 0;
}

/* --- the kernel: ELF64, PT_LOAD at physical addresses --- */

typedef struct {
    u8 ident[16]; u16 type, machine; u32 version; u64 entry, phoff, shoff;
    u32 flags; u16 ehsize, phentsize, phnum, shentsize, shnum, shstrndx;
} Elf64_Ehdr;
typedef struct { u32 type, flags; u64 offset, vaddr, paddr, filesz, memsz, align; } Elf64_Phdr;

static u64 kernelEntry;

static int PlaceKernel(u8 *file, u64 size)
{
    Elf64_Ehdr *eh = (Elf64_Ehdr *)file;
    if (size < sizeof *eh || eh->ident[0] != 0x7F || eh->ident[1] != 'E' || eh->ident[2] != 'L'
        || eh->ident[3] != 'F' || eh->ident[4] != 2 || eh->machine != 62
        || eh->phoff + (u64)eh->phnum * sizeof(Elf64_Phdr) > size) {
        Fail("the kernel is not an x86-64 ELF", kernelPath, 0);
        return 0;
    }
    /* the page ranges of all PT_LOAD segments, merged where they touch */
    u64 lo[16], hi[16];
    int n = 0;
    for (int i = 0; i < eh->phnum; i++) {
        Elf64_Phdr *ph = (Elf64_Phdr *)(file + eh->phoff + i * sizeof(Elf64_Phdr));
        if (ph->type != 1 || ph->memsz == 0)
            continue;
        if (ph->filesz > ph->memsz || ph->offset + ph->filesz > size || ph->paddr + ph->memsz > 0x100000000ULL) {
            Fail("a kernel segment is not valid", kernelPath, ph->paddr);
            return 0;
        }
        u64 a = ph->paddr & ~4095ULL, b = (ph->paddr + ph->memsz + 4095) & ~4095ULL;
        int merged = 0;
        for (int k = 0; k < n; k++)
            if (a <= hi[k] && b >= lo[k]) {
                if (a < lo[k]) lo[k] = a;
                if (b > hi[k]) hi[k] = b;
                merged = 1;
            }
        if (!merged && n >= 16) {          /* 2026-12-10 review: was dropped, then copied to unallocated memory */
            Fail("the kernel has more than 16 separate segment ranges", kernelPath, ph->paddr);
            return 0;
        }
        if (!merged) {
            lo[n] = a;
            hi[n] = b;
            n++;
        }
    }
    for (int k = 0; k < n; k++) {
        u64 at = lo[k];
        EFI_STATUS st = BS->AllocatePages(AllocateAddress, EfiLoaderCode, (hi[k] - lo[k]) / 4096, &at);
        if (st != EFI_SUCCESS) {
            Print("Magnos loader: the kernel's place ");
            PrintHex(lo[k]);
            Print(" - ");
            PrintHex(hi[k]);
            return (int)(Fail("is not free", 0, st) == 0);
        }
        memset((void *)lo[k], 0, hi[k] - lo[k]);
    }
    for (int i = 0; i < eh->phnum; i++) {
        Elf64_Phdr *ph = (Elf64_Phdr *)(file + eh->phoff + i * sizeof(Elf64_Phdr));
        if (ph->type == 1 && ph->filesz > 0)
            memcpy((void *)ph->paddr, file + ph->offset, ph->filesz);
    }
    kernelEntry = eh->entry;
    return 1;
}

/* --- the boot information (Multiboot2) --- */

static u8 *mbi;          /* below 2 GiB (BOOT_LIMIT) */
static u32 mbiLen;
#define MBI_PAGES 32

static u8 *TagBegin(u32 type)
{
    u8 *t = mbi + mbiLen;
    *(u32 *)t = type;
    *(u32 *)(t + 4) = 8;
    return t;
}

static void TagEnd(u8 *t, u32 size)
{
    *(u32 *)(t + 4) = size;
    mbiLen += (size + 7) & ~7U;
}

static void TagString(u32 type, const char *s)
{
    u8 *t = TagBegin(type);
    u32 n = 0;
    while (s[n]) {
        t[8 + n] = (u8)s[n];
        n++;
    }
    t[8 + n] = 0;
    TagEnd(t, 8 + n + 1);
}

/* field position of a GOP bit mask (lowest set bit) and its size */
/* 1, or 0 for a mask that is empty or not one run of bits */
static int MaskField(u32 m, u8 *pos, u8 *size)
{
    u8 p = 0, s = 0;
    if (!m)
        return 0;
    while (!(m & 1)) { m >>= 1; p++; }
    while (m & 1) { m >>= 1; s++; }
    *pos = p;
    *size = s;
    return m == 0;
}

static void TagFramebuffer(void)
{
    EFI_GOP *gop;
    if (BS->LocateProtocol(&GopGuid, 0, (void **)&gop) != EFI_SUCCESS || !gop->Mode || !gop->Mode->Info)
        return;
    EFI_GOP_MODE_INFO *mi = gop->Mode->Info;
    u8 rp, rs, gp, gs, bp, bs;
    u32 bpp = 32;
    if (mi->PixelFormat == 0) {            /* PixelRedGreenBlueReserved8BitPerColor */
        rp = 0; gp = 8; bp = 16; rs = gs = bs = 8;
    } else if (mi->PixelFormat == 1) {     /* PixelBlueGreenRedReserved8BitPerColor */
        bp = 0; gp = 8; rp = 16; rs = gs = bs = 8;
    } else if (mi->PixelFormat == 2) {     /* PixelBitMask: channels of any width (10:10:10:2 ...) */
        u32 r = mi->RedMask, g = mi->GreenMask, b = mi->BlueMask, x = mi->ReservedMask;
        if (!MaskField(r, &rp, &rs) || !MaskField(g, &gp, &gs) || !MaskField(b, &bp, &bs)
            || (r & g) || (r & b) || (g & b) || (x & (r | g | b)))
            return;                        /* masks the console cannot draw with: no framebuffer */
        u32 all = r | g | b | x;
        bpp = all >> 24 ? 32 : all >> 16 ? 24 : 16;   /* the pixel: up to the highest mask bit */
    } else
        return;                            /* PixelBltOnly: no framebuffer */
    u32 pitch = mi->PixelsPerScanLine * (bpp / 8);
    if (mi->HorizontalResolution > mi->PixelsPerScanLine
        || (u64)pitch * mi->VerticalResolution > gop->Mode->FrameBufferSize)
        return;                            /* more than the framebuffer the GOP reports */
    u8 *t = TagBegin(8);
    *(u64 *)(t + 8) = gop->Mode->FrameBufferBase;
    *(u32 *)(t + 16) = pitch;
    *(u32 *)(t + 20) = mi->HorizontalResolution;
    *(u32 *)(t + 24) = mi->VerticalResolution;
    t[28] = (u8)bpp;                       /* bits a pixel */
    t[29] = 1;                             /* RGB */
    *(u16 *)(t + 30) = 0;
    t[32] = rp; t[33] = rs; t[34] = gp; t[35] = gs; t[36] = bp; t[37] = bs;
    TagEnd(t, 38);
}

static void TagAcpi(void)
{
    void *v2 = 0, *v1 = 0;
    for (UINTN i = 0; i < ST->NumberOfTableEntries; i++) {
        if (GuidEq(&ST->ConfigurationTable[i].VendorGuid, &Acpi20Guid))
            v2 = ST->ConfigurationTable[i].VendorTable;
        else if (GuidEq(&ST->ConfigurationTable[i].VendorGuid, &Acpi10Guid))
            v1 = ST->ConfigurationTable[i].VendorTable;
    }
    if (v2) {
        u32 len = *(u32 *)((u8 *)v2 + 20);
        if (len < 36 || len > 256)
            len = 36;
        u8 *t = TagBegin(15);
        memcpy(t + 8, v2, len);
        TagEnd(t, 8 + len);
    } else if (v1) {
        u8 *t = TagBegin(14);
        memcpy(t + 8, v1, 20);
        TagEnd(t, 8 + 20);
    }
}

static u32 Mb2Type(u32 efiType)
{
    switch (efiType) {
    case 1: case 2: case 3: case 4: case 7:
        return 1;                          /* loader, boot services, conventional: available */
    case 9:
        return 3;                          /* ACPI reclaimable */
    case 10:
        return 4;                          /* ACPI NVS */
    case 8:
        return 5;                          /* unusable */
    default:
        return 2;                          /* runtime services, MMIO, reserved ... */
    }
}

/* the memory map tag at mbi + at from the EFI map (rebuilt in place) */
static u32 TagMemoryMap(u32 at, u8 *map, UINTN mapSize, UINTN descSize)
{
    u8 *t = mbi + at;
    *(u32 *)t = 6;
    *(u32 *)(t + 8) = 24;                  /* entry size */
    *(u32 *)(t + 12) = 0;                  /* entry version */
    u32 n = 0;
    u8 *e = t + 16;
    for (UINTN off = 0; off + descSize <= mapSize; off += descSize) {
        EFI_MEMORY_DESCRIPTOR *d = (EFI_MEMORY_DESCRIPTOR *)(map + off);
        u32 type = Mb2Type(d->Type);
        u64 base = d->PhysicalStart, len = d->NumberOfPages * 4096;
        /* one entry for neighbours of the same type */
        if (n > 0) {
            u8 *p = e - 24;
            if (*(u32 *)(p + 16) == type && *(u64 *)p + *(u64 *)(p + 8) == base) {
                *(u64 *)(p + 8) += len;
                continue;
            }
        }
        *(u64 *)e = base;
        *(u64 *)(e + 8) = len;
        *(u32 *)(e + 16) = type;
        *(u32 *)(e + 20) = 0;
        e += 24;
        n++;
    }
    u32 size = 16 + n * 24;
    *(u32 *)(t + 4) = size;
    return (size + 7) & ~7U;
}

EFI_STATUS EFIAPI efi_main(EFI_HANDLE image, EFI_SYSTEM_TABLE *st)
{
    Image = image;
    ST = st;
    BS = st->BootServices;
    BS->SetWatchdogTimer(0, 0, 0, 0);
    Print("Magnos loader\n");

    EFI_LOADED_IMAGE_PROTOCOL *li;
    EFI_STATUS s = BS->HandleProtocol(image, &LoadedImageGuid, (void **)&li);
    if (s != EFI_SUCCESS)
        return Fail("no loaded image protocol", 0, s);
    EFI_SIMPLE_FILE_SYSTEM_PROTOCOL *fs;
    s = BS->HandleProtocol(li->DeviceHandle, &SimpleFsGuid, (void **)&fs);
    if (s != EFI_SUCCESS)
        return Fail("no file system on the boot volume", 0, s);
    s = fs->OpenVolume(fs, &Root);
    if (s != EFI_SUCCESS)
        return Fail("cannot open the boot volume", 0, s);
    ReadVolumeSerial(li->DeviceHandle);

    u64 cfgSize;
    u64 cfg = LoadFile("/BOOT/MAGNOS.CFG", &cfgSize, 1, EfiLoaderData);
    if (!cfg)
        return EFI_LOAD_ERROR;
    if (!ParseConfig((const char *)cfg, cfgSize)) {
        if (badLine) {
            char line[48];
            int n = 0;
            while (n < (int)sizeof line - 1 && badLine + n < (const char *)cfg + cfgSize
                   && badLine[n] != '\n' && badLine[n] != '\r')
                n++;
            memcpy(line, badLine, n);
            line[n] = 0;
            return Fail("/BOOT/MAGNOS.CFG: not a kernel / module line:", line, 0);
        }
        return Fail("/BOOT/MAGNOS.CFG: no kernel or no module line", 0, 0);
    }
    for (const char *a = kernelArgs; *a; a++)
        if (StartsWith(a, "$bootvol") && !volSerialKnown)
            return Fail("cannot read the boot volume's FAT serial for $bootvol (root=)", 0, 0);

    u64 ksize;
    u64 kfile = LoadFile(kernelPath, &ksize, 0, EfiLoaderData);
    if (!kfile || !PlaceKernel((u8 *)kfile, ksize))
        return EFI_LOAD_ERROR;

    u64 modAt[MAX_MODULES], modSize[MAX_MODULES];
    for (int i = 0; i < modCount; i++) {
        modAt[i] = LoadFile(modPath[i], &modSize[i], 1, EfiLoaderData);
        if (!modAt[i])
            return EFI_LOAD_ERROR;
        if (!ModuleFits(modAt[i], modSize[i]))
            return Fail("a module ends past 2 GiB (the kernel keeps its end as a 32-bit signed int):", modPath[i], modAt[i] + modSize[i]);
    }

    /* 5-level paging: the kernel's entry cannot leave it (see the top) */
    u64 cr4;
    __asm__ volatile("mov %%cr4, %0" : "=r"(cr4));
    if (cr4 & (1ULL << 12))
        return Fail("5-level paging is on (CR4.LA57); Magnos uses 4-level page tables", 0, cr4);

    /* the boot information */
    u64 mb = BOOT_LIMIT;
    s = BS->AllocatePages(AllocateMaxAddress, EfiLoaderData, MBI_PAGES, &mb);
    if (s != EFI_SUCCESS)
        return Fail("no memory for the boot information", 0, s);
    mbi = (u8 *)mb;
    memset(mbi, 0, MBI_PAGES * 4096);
    mbiLen = 8;
    char cmd[300];
    BuildCmdLine(cmd, sizeof cmd);
    TagString(1, cmd);
    TagString(2, "Magnos EFI loader 1.2.0");
    for (int i = 0; i < modCount; i++) {
        u8 *t = TagBegin(3);
        *(u32 *)(t + 8) = (u32)modAt[i];
        *(u32 *)(t + 12) = (u32)(modAt[i] + modSize[i]);
        u32 n = 0;
        while (modPath[i][n]) {
            t[16 + n] = (u8)modPath[i][n];
            n++;
        }
        t[16 + n] = 0;
        TagEnd(t, 16 + n + 1);
    }
    TagFramebuffer();
    {
        u8 *t = TagBegin(12);
        *(u64 *)(t + 8) = (u64)ST;
        TagEnd(t, 16);
    }
    TagAcpi();

    /* the memory map last: read, tag, ExitBootServices - read again if the
     * key went stale (the map buffer is big enough: no allocation between) */
    UINTN mapSize = 0, key, descSize;
    u32 descVer;
    BS->GetMemoryMap(&mapSize, 0, &key, &descSize, &descVer);
    UINTN mapCap = mapSize + 64 * 64;
    u64 mapBuf = BOOT_LIMIT;
    s = BS->AllocatePages(AllocateMaxAddress, EfiLoaderData, (mapCap + 4095) / 4096, &mapBuf);
    if (s != EFI_SUCCESS)
        return Fail("no memory for the memory map", 0, s);
    u32 mmapAt = mbiLen;
    Print("Magnos loader: starting the kernel\n");
    for (int tries = 0; tries < 4; tries++) {
        mapSize = mapCap;
        s = BS->GetMemoryMap(&mapSize, (EFI_MEMORY_DESCRIPTOR *)mapBuf, &key, &descSize, &descVer);
        if (s != EFI_SUCCESS)
            return Fail("cannot read the memory map", 0, s);
        if (16 + (mapSize / descSize) * 24 + 8 > MBI_PAGES * 4096 - mmapAt)
            return Fail("the memory map does not fit the boot information", 0, mapSize);
        mbiLen = mmapAt + TagMemoryMap(mmapAt, (u8 *)mapBuf, mapSize, descSize);
        u8 *end = mbi + mbiLen;
        *(u32 *)end = 0;
        *(u32 *)(end + 4) = 8;
        mbiLen += 8;
        *(u32 *)mbi = mbiLen;
        *(u32 *)(mbi + 4) = 0;
        s = BS->ExitBootServices(image, key);
        if (s == EFI_SUCCESS) {
            /* the kernel's entry (boot.asm _start): eax the Multiboot2 magic,
             * rbx the boot information; it never returns */
            __asm__ volatile("cli\n\tjmp *%2"
                             : : "a"(0x36D76289u), "b"((u64)mbi), "c"(kernelEntry) : "memory");
            for (;;)
                __asm__ volatile("hlt");
        }
    }
    return Fail("ExitBootServices kept failing", 0, s);
}
