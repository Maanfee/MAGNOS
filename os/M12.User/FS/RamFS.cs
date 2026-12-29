namespace M12.User;

/// <summary>
/// Built-in fallback filesystem used when no FAT32 volume is ready - a tiny
/// fixed-size (MAX_FILES files, MAX_SIZE bytes each) in-memory table.
///
/// Previously this was smeared across two places - its own state and
/// Open()/Create()/ListDir() logic sitting directly inside VFS, and just
/// its IFileSystem half (ReadAt/WriteAt) split out into a separate
/// RamFsBackend class in FS/IFileSystem.cs. Consolidated here into one real
/// sibling to FAT32.cs, matching the VFS/RamFS/FAT32 shape this driver was
/// always described as having, instead of RamFS being half-inside VFS
/// itself. VFS.Open/Create/ListDir/Lseek/Fstat now call the static methods
/// here directly, exactly the way they already called FAT32's.
///
/// Static, like FAT32.cs, for everything except the two IFileSystem methods -
/// there's only ever one RamFS (the boot-time fallback, not something
/// mounted per-path), so one shared static table is the right model. The
/// instance side (ReadAt/WriteAt) exists purely so VFS.Read/Write can
/// dispatch to it polymorphically alongside FatFsBackend through the same
/// IFileSystem reference - see FS/IFileSystem.cs's doc comment for why that
/// pair of operations (and only those two) is the real cross-backend
/// polymorphism, while Open/Create/ListDir stay as VFS's own if/else because
/// FAT and RamFS run genuinely different algorithms there.
/// </summary>
public sealed class RamFS : IFileSystem
{
    public const int MAX_FILES = RamOps.MAX_FILES;   // the wire format (Servers/Protocol/RamProtocol.cs)
    public const int MAX_NAME = RamOps.MAX_NAME;
    public const int MAX_SIZE = RamOps.MAX_SIZE;

    public struct FileRecord
    {
        public int fileUsed;
        public int fileLen;
        // Hard link: -1 = this slot owns data; else data lives at linkTarget.
        public int linkTarget;
        // 1 = the last name of this slot's data is gone, VFS still has it
        // open: data and slot (the file's identity) stay until Release
        public int held;
    }

    public static FileRecord[] FileTable;
    // 64-bit physical addressing: these are real physical
    // frame addresses (FsMem.AllocFrame() results), which can now exceed
    // the old 1GB/4GB ceiling - see FsMem.MaxPhysMemSize's own comment.
    // name: MAX_FILES * MAX_NAME bytes in a kernel page
    private static long nameBase;
    public static long dataBase;

    public static void Initialize()
    {
        FileTable = new FileRecord[MAX_FILES];
        int i = 0;
        while (i < MAX_FILES)
        {
            FileTable[i].fileUsed = 0;
            FileTable[i].fileLen = 0;
            FileTable[i].linkTarget = -1;
            FileTable[i].held = 0;
            i = i + 1;
        }

        nameBase = FsMem.AllocFrame();
        dataBase = FsMem.AllocFrame();
        if (nameBase == 0 || dataBase == 0)
        {
            Console.WriteLine("RamFS: alloc failed");
            return;
        }
        FsMem.ZeroPage(nameBase);
        FsMem.ZeroPage(dataBase);

        // Seed a demo file: hello.txt -> "Hello M12\n"
        int hi = CreateFile();
        if (hi >= 0)
            WriteInodeBytes(hi, 0);
        Console.WriteLine("RamFS: ready");
    }

    // ---- IFileSystem (instance methods - see the class doc comment above) ----

    // IFileSystem takes `long size, long pos` (FAT32's real 0..4GiB-1
    // range): RamFS itself never needs the extra
    // range (MAX_SIZE caps every file at 256 bytes), so `pos` is narrowed
    // back to `int` once at entry - always exact, since WriteAt below never
    // lets fileLen/pos grow past MAX_SIZE in the first place.
    public int ReadAt(int ino, long size, long pos, long userBuf, int len)
    {
        if (ino < 0 || ino >= MAX_FILES)
            return Capability.Fail(Capability.EIO);
        int p = (int)pos;
        int flen = FileTable[DataIno(ino)].fileLen;
        if (p >= flen)
            return 0;
        int n = flen - p;
        if (n > len)
            n = len;

        int dino = DataIno(ino);
        long src = dataBase + dino * MAX_SIZE + p;
        // VFS.Read already validated [userBuf, userBuf+len) ForWrite.
        if (UserCopy.CopyToUser(userBuf, src, n) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        return n;
    }

    public int WriteAt(int ino, long size, long pos, long userBuf, int len)
    {
        if (ino < 0 || ino >= MAX_FILES)
            return Capability.Fail(Capability.EIO);
        if (len <= 0)
            return 0;
        int p = (int)pos;
        // At the size limit: EFBIG, never 0 - a write of n > 0 bytes that
        // returns 0 is retried forever by every caller that loops (glibc's
        // stdio hung on it: `test cstress`).
        if (p >= MAX_SIZE)
            return Capability.Fail(Capability.EFBIG);
        int n = MAX_SIZE - p;
        if (n > len)
            n = len;

        long dst = dataBase + DataIno(ino) * MAX_SIZE + p;
        // A write past the end leaves a gap that reads as zeros (POSIX),
        // not whatever an earlier, longer content left in the slot.
        int gap = FileTable[DataIno(ino)].fileLen;
        while (gap < p)
        {
            FsMem.WriteU8(dataBase + DataIno(ino) * MAX_SIZE + gap, 0);
            gap = gap + 1;
        }
        // VFS.Write already validated [userBuf, userBuf+len) readable.
        if (UserCopy.CopyFromUser(dst, userBuf, n) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        int newPos = p + n;
        // Always extend the DATA owner — link-name slots share payload via
        // linkTarget and must not keep a divergent fileLen.
        int dino = DataIno(ino);
        if (newPos > FileTable[dino].fileLen)
            FileTable[dino].fileLen = newPos;
        return n;
    }

    // ---- path / name-table operations (static - VFS calls these directly, same as it calls FAT32's) ----


    /// <summary>truncate: the data of ino becomes len bytes - grown with
    /// zeros, or cut. 0, or -1 EINVAL (a bad ino) / EFBIG (past MAX_SIZE).</summary>
    public static int SetLen(int ino, int len)
    {
        if (ino < 0 || ino >= MAX_FILES || len < 0 || InUse(DataIno(ino)) == 0)
            return Capability.Fail(Capability.EINVAL);
        if (len > MAX_SIZE)
            return Capability.Fail(Capability.EFBIG);
        int dino = DataIno(ino);
        int i = FileTable[dino].fileLen;
        while (i < len)
        {
            FsMem.WriteU8(dataBase + dino * MAX_SIZE + i, 0);
            i = i + 1;
        }
        FileTable[dino].fileLen = len;
        return 0;
    }

    /// <summary>O_TRUNC: the data ino reaches length 0 (every name of it - a
    /// hard link shares the data). 0, or -1 EINVAL for a bad ino.</summary>
    public static int Truncate(int ino)
    {
        if (ino < 0 || ino >= MAX_FILES || InUse(DataIno(ino)) == 0)
            return Capability.Fail(Capability.EINVAL);
        FileTable[DataIno(ino)].fileLen = 0;
        return 0;
    }

    public static int DataIno(int ino)
    {
        if (ino < 0 || ino >= MAX_FILES)
            return ino;
        int t = FileTable[ino].linkTarget;
        if (t >= 0 && t < MAX_FILES)
            return t;
        return ino;
    }


    /// <summary>How many directory names currently reference this data owner.</summary>
    public static int CountNamesFor(int dataIno)
    {
        int n = 0;
        int i = 0;
        while (i < MAX_FILES)
        {
            if (FileTable[i].fileUsed != 0 && DataIno(i) == dataIno)
                n = n + 1;
            i = i + 1;
        }
        return n;
    }

    // 1 = slot dataIno's data is a file's: some name, or an open file, has it
    private static int InUse(int dataIno)
    {
        if (FileTable[dataIno].held != 0 || CountNamesFor(dataIno) != 0)
            return 1;
        return 0;
    }

    /// <summary>A slot for a new name: no name in it, and no other name's data
    /// either - a slot whose own name is unlinked still holds the data of its
    /// other names, or of the fds open on it (UnlinkName). -1 = the table is
    /// full.</summary>
    private static int FreeSlot()
    {
        int i = 0;
        while (i < MAX_FILES)
        {
            if (FileTable[i].fileUsed == 0 && InUse(i) == 0)
                return i;
            i = i + 1;
        }
        return -1;
    }

    /// <summary>
    /// Hard link: create a new name (pathPtr) sharing data with srcIno.
    /// Returns new slot index, or -1.
    /// </summary>
    public static int LinkFrom(int srcIno, nint newPathPtr)
    {
        if (srcIno < 0 || srcIno >= MAX_FILES)
            return -1;
        int real = DataIno(srcIno);
        // At least one directory name must still reference this data.
        if (real < 0 || real >= MAX_FILES)
            return -1;
        if (CountNamesFor(real) <= 0)
            return -1;
        if (FindByPath(newPathPtr) >= 0)
            return -1; // EEXIST

        int slot = FreeSlot();
        if (slot < 0)
            return -1;

        FileTable[slot].fileUsed = 1;
        FileTable[slot].fileLen = FileTable[real].fileLen; // cache only; WriteAt uses DataIno
        FileTable[slot].linkTarget = real;

        // copy name (skip leading slash)
        nint p = newPathPtr;
        if ((UserCopy.PathByte(p)) == 47)
            p = p + 1;
        int ni = 0;
        while (ni < MAX_NAME - 1)
        {
            int ch = UserCopy.PathByte(p + ni);
            WriteNameByte(slot, ni, ch);
            if (ch == 0)
                break;
            ni = ni + 1;
        }
        WriteNameByte(slot, MAX_NAME - 1, 0);
        return slot;
    }

    /// <summary>
    /// Unlink one name slot. Data payload is cleared only when no other
    /// directory names still reference the same DataIno (hard-link nlink).
    /// keep = 1: VFS has the file open - if this was its last name, the data
    /// and its slot stay until Release (result 1; 0 = nothing to release).
    /// -1 = no such name.
    /// </summary>
    public static int UnlinkName(nint pathPtr, int keep)
    {
        int slot = FindByPath(pathPtr);
        if (slot < 0)
            return -1;
        int real = DataIno(slot);
        // the name only: when this slot also owns the data, its length stays
        // until the last name goes (the slot is not free until then: FreeSlot)
        FileTable[slot].fileUsed = 0;
        FileTable[slot].linkTarget = -1;
        int n = 0;
        while (n < MAX_NAME)
        {
            WriteNameByte(slot, n, 0);
            n = n + 1;
        }
        if (slot != real)
            FileTable[slot].fileLen = 0;
        if (CountNamesFor(real) != 0)
            return 0;
        if (keep != 0)
        {
            FileTable[real].held = 1;
            return 1;
        }
        FileTable[real].fileLen = 0;
        return 0;
    }

    /// <summary>The last fd of a file without a name is closed: its slot is
    /// free (nothing to do for a slot that is not held).</summary>
    public static int Release(int ino)
    {
        if (ino < 0 || ino >= MAX_FILES || FileTable[ino].held == 0)
            return 0;
        FileTable[ino].held = 0;
        FileTable[ino].fileLen = 0;
        return 0;
    }

    public static int FindByPath(nint pathPtr)
    {
        int i = 0;
        while (i < MAX_FILES)
        {
            if (FileTable[i].fileUsed != 0 && NameEqualsUser(i, pathPtr) != 0)
                return i;
            i = i + 1;
        }
        return -1;
    }

    public static int CreateFileFromUser(nint pathPtr)
    {
        int slot = FreeSlot();
        if (slot < 0)
            return -1;

        // copy name (skip leading slash)
        nint p = pathPtr;
        int c0 = UserCopy.PathByte(p);
        if (c0 == 47) // '/'
            p = p + 1;

        int ni = 0;
        while (ni < MAX_NAME - 1)
        {
            int ch = UserCopy.PathByte(p + ni);
            WriteNameByte(slot, ni, ch);
            if (ch == 0)
                break;
            ni = ni + 1;
        }
        WriteNameByte(slot, MAX_NAME - 1, 0);
        FileTable[slot].fileUsed = 1;
        FileTable[slot].fileLen = 0;
        FileTable[slot].linkTarget = -1;
        return slot;
    }

    private static int CreateFile()
    {
        // only used at init with kernel string — write via known bytes
        int slot = FreeSlot();
        if (slot < 0)
            return -1;
        // hardcode hello.txt
        WriteNameByte(slot, 0, 104); // h
        WriteNameByte(slot, 1, 101); // e
        WriteNameByte(slot, 2, 108); // l
        WriteNameByte(slot, 3, 108); // l
        WriteNameByte(slot, 4, 111); // o
        WriteNameByte(slot, 5, 46);  // .
        WriteNameByte(slot, 6, 116); // t
        WriteNameByte(slot, 7, 120); // x
        WriteNameByte(slot, 8, 116); // t
        WriteNameByte(slot, 9, 0);
        FileTable[slot].fileUsed = 1;
        FileTable[slot].fileLen = 0;
        return slot;
    }

    private static void WriteInodeBytes(int ino, int offset)
    {
        // "Hello M12\n" hardcode for seed
        long dst = dataBase + DataIno(ino) * MAX_SIZE + offset;
        WriteDataByte(dst + 0, 72);
        WriteDataByte(dst + 1, 101);
        WriteDataByte(dst + 2, 108);
        WriteDataByte(dst + 3, 108);
        WriteDataByte(dst + 4, 111);
        WriteDataByte(dst + 5, 32);
        WriteDataByte(dst + 6, 77);
        WriteDataByte(dst + 7, 49);
        WriteDataByte(dst + 8, 50);
        WriteDataByte(dst + 9, 10);
        FileTable[ino].fileLen = 10;
    }

    private static void WriteDataByte(long addr, int b)
    {
        long aligned = addr & -4L;
        int shift = (int)(addr & 3) * 8;
        int word = FsMem.ReadU32(aligned);
        int mask = 255 << shift;
        word = (word & ~mask) | ((b & 255) << shift);
        FsMem.WriteU32(aligned, word);
    }

    private static void WriteNameByte(int ino, int index, int b)
    {
        long addr = nameBase + ino * MAX_NAME + index;
        WriteDataByte(addr, b);
    }

    public static int ReadNameByte(int ino, int index)
    {
        long addr = nameBase + ino * MAX_NAME + index;
        long aligned = addr & -4L;
        int shift = (int)(addr & 3) * 8;
        return (FsMem.ReadU32(aligned) >> shift) & 255;
    }

    public static int ReadDir(int index, int nameBuf, int maxLen)
    {
        if (index < 0 || index >= MAX_FILES) return -1;
        if (FileTable[index].fileUsed == 0) return 0;
        // SECURITY: writes the entry name INTO nameBuf - requires Writable.
        if (UserAccess.IsValidUserBufferForWrite(nameBuf, maxLen) == 0) return Capability.Fail(Capability.EFAULT);
        int n = 0;
        while (n < maxLen - 1 && n < MAX_NAME)
        {
            int ch = ReadNameByte(index, n);
            if (UserCopy.WriteU8ToUser(nameBuf + n, ch) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT); // validated above; unreachable
            if (ch == 0) return n;
            n = n + 1;
        }
        return n;
    }

    private static int NameEqualsUser(int ino, nint pathPtr)
    {
        nint p = pathPtr;
        int c0 = UserCopy.PathByte(p);
        if (c0 == 47)
            p = p + 1;
        int i = 0;
        while (i < MAX_NAME)
        {
            int a = ReadNameByte(ino, i);
            int b = UserCopy.PathByte(p + i);
            if (a >= 97 && a <= 122) a = a - 32;
            if (b >= 97 && b <= 122) b = b - 32;
            if (a != b)
                return 0;
            if (a == 0)
                return 1;
            i = i + 1;
        }
        return 1;
    }
}
