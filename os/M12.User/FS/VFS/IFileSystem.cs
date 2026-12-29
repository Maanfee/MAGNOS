namespace M12.User;

/// <summary>
/// One VFS backend's fd-level byte I/O. This is deliberately narrow: Read()/
/// Write()'s old FAT-vs-RamFS branches were genuinely "same operation,
/// different backend" (only "where do the bytes live" differs) - real
/// polymorphism. Open()/Create()/MkDir()/ListDir()/Delete() are NOT included
/// here on purpose: FAT and RamFS run real different algorithms for those
/// (FAT: Lookup+EnsureMeta+CheckAccess+O_TRUNC handling; RamFS: FindByPath+
/// its own create-on-miss path), not two implementations of one operation -
/// forcing those into a shared interface would paper over a real difference
/// instead of expressing it. VFS keeps their existing if/else, calling
/// RamFS's static methods directly (see FS/RamFS.cs) the same way it already
/// calls FAT32's.
///
/// `ino` identifies a file WITHIN this backend (a FAT cluster number for
/// FatFsBackend, a RamFS inode index for RamFS) - VFS itself still owns
/// fdPos/fdPid/fdFlags/generic fd validation and calls into a backend only
/// after those checks already passed.
///
/// The two implementations live apart: FatFsBackend right below (a thin
/// wrapper, small enough to sit next to the interface it exists only to
/// satisfy), RamFS in its own file (FS/RamFS.cs) since it's a real sibling
/// filesystem with its own state and static Open/Create/ListDir-facing API,
/// not just an adapter.
/// </summary>
public interface IFileSystem
{
    /// <summary>Read up to len bytes of ino (whose current size is `size`) at
    /// byte offset pos into userBuf. Returns bytes actually read (0 at EOF), or -1.
    /// size/pos are `long` so a FAT32 file's real 0..4GiB-1
    /// size/offset range round-trips correctly - see Servers/Protocol/FatProtocol.cs's lastSize
    /// field comment. len stays `int`: one Read()/Write() syscall only ever
    /// moves a small, buffer-bounded chunk, never the whole file at once.</summary>
    int ReadAt(int ino, long size, long pos, long userBuf, int len);

    /// <summary>Write up to len bytes from userBuf into ino at byte offset pos.
    /// Returns bytes actually written, or -1.</summary>
    int WriteAt(int ino, long size, long pos, long userBuf, int len);
}

/// <summary>
/// Thin IFileSystem adapter over the existing static FAT32 driver.
/// Servers/Protocol/FatProtocol.cs itself is deliberately untouched here - it's a `public static
/// class` with ~25 static methods and ~44 external call sites elsewhere
/// (Process's boot/exec path in particular), so converting it to an
/// instance class to implement this interface directly would mean touching
/// every one of those call sites for no benefit beyond this file. This
/// wrapper only reproduces the two calls VFS.Read/Write already made
/// directly against FAT32's static API.
/// </summary>
public sealed class FatFsBackend : IFileSystem
{
    public int ReadAt(int ino, long size, long pos, long userBuf, int len)
    {
        FatClient.SetTarget(ino, size);
        return FatClient.ReadAt(pos, userBuf, len);
    }

    public int WriteAt(int ino, long size, long pos, long userBuf, int len)
    {
        FatClient.SetTarget(ino, size);
        return FatClient.WriteAt(pos, userBuf, len);
    }
}

/// <summary>VFS's IFileSystem for RamFS-backed fds (was the RamFS instance).</summary>
public sealed class RamProxy : IFileSystem
{
    public int ReadAt(int ino, long size, long pos, long userBuf, int len)
    {
        return RamClient.ReadAt(ino, pos, userBuf, len);
    }

    public int WriteAt(int ino, long size, long pos, long userBuf, int len)
    {
        return RamClient.WriteAt(ino, pos, userBuf, len);
    }
}
