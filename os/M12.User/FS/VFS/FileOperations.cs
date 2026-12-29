namespace M12.User;

public static partial class VFS
{
    // The public file syscalls built on the pools above: Open/Close/Read/
    // Write/Lseek/Stat/ReadDir, Link/Mkdir/Unlink/Rmdir/Rename/ListDir, and
    // stdout/stderr routing. Owns no state of its own.

    /// <summary>Unified directory listing (FAT or RamFS). pathPtr==0 or "" -> root.</summary>

    /// <summary>
    /// List directory contents via an open directory FD.
    /// </summary>
    public static int ReadDir(int fd, long userBuf, int maxLen)
    {
        int __vfsLk = VfsLock();

        int ofd = CurOfd(fd);
        if (ofd < 0)
        {
            int __vr = Capability.Fail(Capability.EBADF); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (UserAccess.IsValidUserBufferForWrite(userBuf, maxLen) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        int ino = OfdTable[ofd].ofdFile;
        if (OfdTable[ofd].ofdBackend == BACKEND_DEV)
        {
            int __vr = Capability.Fail(Capability.ENOTDIR); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (ino < 0 || ino >= InodeCap)
        {
            int __vr = Capability.Fail(Capability.EBADF); VfsUnlock(__vfsLk);
            return __vr;
        }
        if ((InodeTable[ino].InoMode & S_IFDIR) == 0)
        {
            int __vr = Capability.Fail(Capability.ENOTDIR); VfsUnlock(__vfsLk);
            return __vr;
        }
        int be = OfdTable[ofd].ofdBackend;
        if (IsFatBe(be) != 0 && InodeTable[ino].InoKey <= 0)
        {
            VfsUnlock(__vfsLk);
            return 0;                            // removed while open (Rmdir): empty
        }
        if (FatOn(be) != 0)
        {
            int __vr = FatClient.ListDirCluster(InodeTable[ino].InoKey, userBuf, maxLen); VfsUnlock(__vfsLk);
            return __vr;
        }
        {
            int __vr = Capability.Fail(Capability.ENOTDIR); VfsUnlock(__vfsLk); return __vr;
        }
    }

    /// <summary>
    /// Unlink a file via the VFS (dentry invalidate + backend delete).
    /// </summary>

    /// <summary>
    /// POSIX link(2): hard link on RAM mounts only. Both paths must be on
    /// the same RAM mount; FAT returns EPERM. Semantics:
    ///   - one InodeTable row keyed by DataIno
    ///   - InoNlink incremented
    ///   - Open/Read/Write on either name share InoSize and payload
    ///   - Unlink drops one nlink; data freed when nlink hits 0 and no open fds
    /// </summary>
    public static int Link(nint oldPtr, nint newPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(oldPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (UserAccess.IsValidUserCString(newPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }

        // Identical paths: no-op success (POSIX allows link to self as EEXIST
        // or success; we treat exact same string as EEXIST if name already
        // resolves - simpler: require distinct names).
        int same = 1;
        int k = 0;
        while (true)
        {
            int a = UserCopy.PathByte(oldPtr + k);
            int b = UserCopy.PathByte(newPtr + k);
            if (a != b)
            {
                same = 0;
                break;
            }
            if (a == 0)
                break;
            k = k + 1;
            if (k > 256)
                break;
        }
        if (same != 0)
        {
            int __vr = Capability.Fail(Capability.EEXIST); VfsUnlock(__vfsLk);
            return __vr;
        }

        int mntOld = FindMount(oldPtr);
        int mntNew = FindMount(newPtr);
        if (mntOld != mntNew)
        {
            int __vr = Capability.Fail(Capability.EINVAL); VfsUnlock(__vfsLk);
            return __vr;
        } // EXDEV
        if (GetMountBackend(mntOld) != BACKEND_RAM)
        {
            int __vr = Capability.Fail(Capability.EPERM); VfsUnlock(__vfsLk);
            return __vr;
        } // FAT: no hard links

        nint newRel = newPtr;
        nint scratch = PathScratch();
        if (mntOld != RootMount && MountTable[mntOld].MntPathLen > 0)
        {
            if (scratch == 0)
            {
                int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
                return __vr;
            }
            // old only needs ResolvePathIdentity(full path); new needs relative name
            nint scratch2 = scratch + 64;
            if (PathRelativeToMount(mntNew, newPtr, scratch2, 64) == 0)
            {
                int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
                return __vr;
            }
            newRel = scratch2;
        }

        if (ResolvePathIdentity(oldPtr) != 0)
        {
            int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (lastInoBackend != BACKEND_RAM)
        {
            int __vr = Capability.Fail(Capability.EPERM); VfsUnlock(__vfsLk);
            return __vr;
        }

        int srcKey = lastInoKey; // DataIno

        // Refuse if new name already exists (any mount path)
        if (ResolvePathIdentity(newPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EEXIST); VfsUnlock(__vfsLk);
            return __vr;
        }

        int slot = RamClient.LinkFrom(srcKey, newRel);
        if (slot < 0)
        {
            // Distinguish full table vs other failure
            if (RamClient.FindByPath(newRel) >= 0)
            {
                int __vr = Capability.Fail(Capability.EEXIST); VfsUnlock(__vfsLk);
                return __vr;
            }
            {
                int __vr = Capability.Fail(Capability.ENOMEM); VfsUnlock(__vfsLk);
                return __vr;
            }
        }

        int mi = FindInode(BACKEND_RAM, srcKey);
        if (mi < 0)
            mi = GetOrCreateInodeMeta(BACKEND_RAM, srcKey, MODE_FILE, Capability.GetEuid(Process.GetCurrentId()));
        if (mi < 0)
        {
            int __vr = Capability.Fail(Capability.ENOMEM); VfsUnlock(__vfsLk);
            return __vr;
        }
        InodeTable[mi].InoNlink = InodeTable[mi].InoNlink + 1;
        // Keep InoSize in sync with data owner (link does not change size)
        if (srcKey >= 0 && srcKey < RamClient.MAX_FILES)
            InodeTable[mi].InoSize = RamClient.FileLen(srcKey);
        {
            int __vr = 0; VfsUnlock(__vfsLk);
            return __vr;
        }
    }


    /// <summary>
    /// Create a directory. FAT: <see cref="FatClient.MkDir"/>. RAM mounts:
    /// not supported as real directories yet (RamFS is a flat name table) ?
    /// returns ENOTDIR-class ENOENT for non-FAT until a real dir model lands.
    /// </summary>
    public static int Mkdir(nint pathPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }

        int mnt = FindMount(pathPtr);
        int be = GetMountBackend(mnt);

        // Non-root RAM mounts (e.g. /TMP) have no directory model yet.
        if (mnt != RootMount && be == BACKEND_RAM)
        {
            int __vr = Capability.Fail(Capability.ENOSYS); VfsUnlock(__vfsLk);
            return __vr;
        }

        // Prefer FAT whenever the volume is up. Do not depend on SuperBlock
        // backend alone - a wrong/stale SbBackend used to force ENOENT here
        // even when FatClient.MkDir would have succeeded.
        if (FatClient.ReadyFor(pathPtr) != 0)
        {
            int r = FatClient.MkDir(pathPtr);
            if (r == 0)
            {
                // a new entry: no cached name or identity can be its
                InvalidateDentry(pathPtr);
                if (ResolvePathIdentity(pathPtr) == 0 && IsFatBe(lastInoBackend) != 0)
                    FreshFatIdentity(lastInoKey);
                EnsureInodeMeta(pathPtr, 1);
            }
            {
                int __vr = r; VfsUnlock(__vfsLk);
                return __vr;
            }
        }

        {
            int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    public static int Unlink(nint pathPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }

        int mnt = FindMount(pathPtr);
        int be = GetMountBackend(mnt);

        if (IsFatBe(be) != 0 && FatClient.ReadyFor(pathPtr) != 0)
        {
            if (FatClient.ResolveDir(pathPtr) == 0)
            {
                int __vr = Capability.Fail(Capability.EISDIR); VfsUnlock(__vfsLk);
                return __vr;
            }
            // Resolve identity before Delete clears directory metadata; the
            // link drops only once the entry is really gone. The file is
            // kept (without a name) unless it is known that no fd holds it.
            int goneKey = 0;
            int miFat = -1;
            int keep = 1;
            if (ResolvePathIdentity(pathPtr) == 0 && lastInoBackend == be)
            {
                goneKey = lastInoKey;
                miFat = FindInode(be, goneKey);
                if (HeldInode(be, goneKey) < 0)
                    keep = 0;
            }
            int r = FatClient.Delete(pathPtr, keep);
            if (r >= 0)
            {
                InvalidateDentry(pathPtr);
                int held = 0;
                if (r == 1)
                    held = FatKept();
                if (held != 1)
                {
                    if (miFat >= 0)
                        DropNlink(miFat);
                    if (goneKey > 0)
                        ForgetCached(goneKey);   // its cluster may be reused: no late write-back
                }
                r = 0;
            }
            {
                int __vr = r; VfsUnlock(__vfsLk);
                return __vr;
            }
        }

        if (be == BACKEND_RAM)
        {
            nint rel = pathPtr;
            nint scratch = PathScratch();
            if (mnt != RootMount && MountTable[mnt].MntPathLen > 0)
            {
                if (scratch == 0 || PathRelativeToMount(mnt, pathPtr, scratch, 64) == 0)
                {
                    int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
                    return __vr;
                }
                rel = scratch;
            }
            int mi = -1;
            if (ResolvePathIdentity(pathPtr) == 0)
                mi = FindInode(lastInoBackend, lastInoKey);
            int held = 0;
            if (mi >= 0 && InodeTable[mi].InoRefcount > 0)
                held = 1;
            int ur = RamClient.UnlinkName(rel, held);
            if (ur < 0)
            {
                int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
                return __vr;
            }
            InvalidateDentry(pathPtr);
            if (ur == 1)
                MakeNameless(mi);            // the last name of an open file
            else if (mi >= 0)
                DropNlink(mi);
            {
                int __vr = 0; VfsUnlock(__vfsLk);
                return __vr;
            }
        }

        {
            int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    /// <summary>Remove an empty directory.</summary>
    public static int Rmdir(nint pathPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }

        int mnt = FindMount(pathPtr);
        int be = GetMountBackend(mnt);
        if (mnt != RootMount && be == BACKEND_RAM)
        {
            int __vr = Capability.Fail(Capability.ENOSYS); VfsUnlock(__vfsLk);
            return __vr;
        }

        if (FatClient.ReadyFor(pathPtr) != 0)
        {
            int mi = -1;
            if (ResolvePathIdentity(pathPtr) == 0)
                mi = FindInode(lastInoBackend, lastInoKey);
            int r = FatClient.RmDir(pathPtr);
            if (r == 0)
            {
                InvalidateDentry(pathPtr);
                if (mi >= 0)
                {
                    // an fd still on it reads an empty directory from now on:
                    // its cluster is free, the next file or directory has it
                    // (key -1: it matches no name again and ReadDir lists
                    // nothing - FreshFatIdentity's way)
                    if (InodeTable[mi].InoRefcount > 0)
                    {
                        UnbindDentriesOf(mi);
                        InodeTable[mi].InoKey = -1;
                    }
                    DropNlink(mi);                   // only once it is gone (ENOTEMPTY keeps it)
                }
            }
            {
                int __vr = r; VfsUnlock(__vfsLk);
                return __vr;
            }
        }
        {
            int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    /// <summary>
    /// rename on the FAT volume - also across directories (FAT32.Rename).
    /// Invalidates both paths (and anything cached below them).
    /// </summary>
    public static int Rename(nint oldPtr, nint newPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(oldPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (UserAccess.IsValidUserCString(newPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        // Same-filesystem only.
        int mOld = FindMount(oldPtr);
        int mNew = FindMount(newPtr);
        if (mOld != mNew)
        {
            int __vr = Capability.Fail(Capability.EINVAL); VfsUnlock(__vfsLk);
            return __vr;
        } // EXDEV
        int fbe = GetMountBackend(mOld);
        if (IsFatBe(fbe) == 0 || FatClient.ReadyFor(oldPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }

        // A target file that rename replaces loses its link and its cached
        // pages, as in Unlink - resolved before the rename moves the name.
        // It is kept (without a name) unless it is known that no fd holds it.
        int goneKey = 0;
        int keep = 1;
        if (FatClient.ResolveDir(newPtr) != 0 && ResolvePathIdentity(newPtr) == 0 && lastInoBackend == fbe)
        {
            goneKey = lastInoKey;
            if (HeldInode(fbe, goneKey) < 0)
                keep = 0;
            if (ResolvePathIdentity(oldPtr) == 0 && lastInoBackend == fbe && lastInoKey == goneKey)
                goneKey = 0;                     // both names are one file
        }

        int r = FatClient.Rename(oldPtr, newPtr, keep);
        if (r >= 0)
        {
            // The renamed file keeps its inode identity (cluster key); its
            // directory entry is a new one: an fd opened by the old name
            // writes the size there (it went to the freed entry - lost).
            int moved = FatClient.GetLastCluster();
            int movedIno = -1;
            if (moved > 0)
                movedIno = FindInode(fbe, moved);
            if (movedIno >= 0)
            {
                InodeTable[movedIno].InoDirLba = FatClient.GetLastDirLba();
                InodeTable[movedIno].InoDirOff = FatClient.GetLastDirOff();
            }
            InvalidateDentry(oldPtr);
            InvalidateDentry(newPtr);
            int held = 0;
            if (r == 1)
                held = FatKept();
            r = 0;
            if (held != 1 && goneKey > 0)
            {
                int gi = FindInode(fbe, goneKey);
                if (gi >= 0)
                    DropNlink(gi);
                ForgetCached(goneKey);
            }
        }
        {
            int __vr = r; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    public static int ListDir(nint pathPtr, long userBuf, int maxLen)
    {
        int __vfsLk = VfsLock();

        // SECURITY: this WRITES the listing into userBuf - must require
        // Writable, not just Present+User (IsValidUserBuffer would let a
        // process that Sys.Protect()'d userBuf read-only still receive a
        // kernel write into it).
        if (UserAccess.IsValidUserBufferForWrite(userBuf, maxLen) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        // The path too (0 = root): it was never validated here - FindMount
        // treats a bad pointer as the root mount, and the FAT branch below
        // then read its first bytes raw, so SYS_FAT_LIST_DIR with a pointer
        // into an unmapped page halted the kernel (found by test ptr).
        if (pathPtr != 0 && UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        // A RamFS mount: its own listing
        if (pathPtr != 0 && FindMount(pathPtr) != RootMount && GetMountBackend(FindMount(pathPtr)) == BACKEND_RAM)
        {
            int mpos = 0;
            int mi3 = 0;
            while (mi3 < RamClient.MAX_FILES)
            {
                if (RamClient.FileUsed(mi3) != 0)
                {
                    int n = 0;
                    while (n < RamClient.MAX_NAME)
                    {
                        int ch = RamClient.ReadNameByte(mi3, n);
                        if (ch == 0)
                            break;
                        if (mpos >= maxLen - 1)
                            break;
                        // userBuf validated (ForWrite) at the top; mpos < maxLen.
                        UserCopy.WriteU8ToUser(userBuf + mpos, ch);
                        mpos = mpos + 1;
                        n = n + 1;
                    }
                    if (mpos < maxLen - 1)
                    {
                        UserCopy.WriteU8ToUser(userBuf + mpos, 32);
                        mpos = mpos + 1;
                    }
                }
                mi3 = mi3 + 1;
            }
            if (mpos < maxLen)
                UserCopy.WriteU8ToUser(userBuf + mpos, 0);
            {
                int __vr = mpos; VfsUnlock(__vfsLk);
                return __vr;
            }
        }

        if ((pathPtr != 0 ? FatClient.ReadyFor(pathPtr) : FatClient.IsReady()) != 0)
        {
            if (pathPtr == 0)
            {
                int __vr = FatClient.ListRoot(userBuf, maxLen); VfsUnlock(__vfsLk);
                return __vr;
            }
            int c0 = UserCopy.PathByte(pathPtr);
            if (c0 == 0)
            {
                int __vr = FatClient.ListRoot(userBuf, maxLen); VfsUnlock(__vfsLk);
                return __vr;
            }
            if (c0 == 47)
            {
                int c1 = UserCopy.PathByte(pathPtr + 1);
                if (c1 == 0)
                {
                    int __vr = FatClient.ListRoot(userBuf, maxLen); VfsUnlock(__vfsLk);
                    return __vr;
                }
            }
            {
                int __vr = FatClient.ListDir(pathPtr, userBuf, maxLen); VfsUnlock(__vfsLk);
                return __vr;
            }
        }
        // RamFS: dump names separated by space
        int pos = 0;
        int i = 0;
        while (i < RamClient.MAX_FILES)
        {
            if (RamClient.FileUsed(i) != 0)
            {
                int n = 0;
                while (n < RamClient.MAX_NAME)
                {
                    int ch = RamClient.ReadNameByte(i, n);
                    if (ch == 0)
                        break;
                    if (pos >= maxLen - 1)
                    {
                        int __vr = pos; VfsUnlock(__vfsLk);
                        return __vr;
                    }
                    UserCopy.WriteU8ToUser(userBuf + pos, ch); // validated at the top
                    pos = pos + 1;
                    n = n + 1;
                }
                if (pos < maxLen - 1)
                {
                    UserCopy.WriteU8ToUser(userBuf + pos, 32);
                    pos = pos + 1;
                }
            }
            i = i + 1;
        }
        {
            int __vr = pos; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    public static int Open(nint pathPtr, int flags)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            int __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        // Terminals (/DEV/TTY*, /DEV/PTMX - TtyManager.cs) are not files.
        int ttyFd = TtyOpenPath(pathPtr, flags);
        if (ttyFd != -2)
        {
            VfsUnlock(__vfsLk);
            return ttyFd;
        }
        // /DEV/NULL, /DEV/ZERO, /DEV/FULL (DevNodes.cs): not files either.
        int devFd = DevOpenPath(pathPtr, flags);
        if (devFd != -2)
        {
            VfsUnlock(__vfsLk);
            return devFd;
        }

        int callerUid = Capability.GetEuid(Process.GetCurrentId());
        if (callerUid < 0)
            callerUid = 0;

        // Populate / hit the dentry cache for existing paths (no lookup:
        // no dentry of another path may be bound below)
        lastDentry = 0;
        if ((flags & O_CREAT) == 0)
            LookupPath(pathPtr);

        // A path on a non-root RamFS mount (e.g. /TMP/...)
        int mntOpen = FindMount(pathPtr);
        if (mntOpen != RootMount && GetMountBackend(mntOpen) == BACKEND_RAM)
        {
            nint scratch = PathScratch();
            nint rel = pathPtr;
            if (scratch != 0 && PathRelativeToMount(mntOpen, pathPtr, scratch, 64) != 0)
                rel = scratch;
            int rino = RamClient.FindByPath(rel);
            if (rino >= 0)
            {
                int fdR = AllocFd();
                if (fdR < 0)
                {
                    int __vr = Capability.Fail(allocFdErr); VfsUnlock(__vfsLk);
                    return __vr;
                }
                int ofdR = CurOfd(fdR);
                int dataR = RamClient.DataIno(rino);
                // O_TRUNC (with write access) empties the file - it used to be
                // ignored on RamFS, so a rewrite kept the old tail (`test helloc`)
                if ((flags & O_TRUNC) != 0 && (flags & (O_WRONLY | O_RDWR)) != 0)
                    RamClient.Truncate(dataR);
                long lenR = RamClient.FileLen(dataR);
                int realR = AcquireInode(BACKEND_RAM, dataR, lenR, MODE_FILE, callerUid);
                if (realR < 0)
                {
                    // no inode slot (every one held open or mapped): undo the fd
                    OfdTable[ofdR].ofdFile = -1;
                    Close(fdR);
                    {
                        int __vr = Capability.Fail(Capability.ENFILE); VfsUnlock(__vfsLk);
                        return __vr;
                    }
                }
                if ((flags & O_TRUNC) != 0 && (flags & (O_WRONLY | O_RDWR)) != 0)
                    InodeTable[realR].InoSize = 0;
                OfdTable[ofdR].ofdBackend = BACKEND_RAM;
                OfdTable[ofdR].ofdFile = realR;
                OfdTable[ofdR].ofdPos = 0;
                OfdTable[ofdR].ofdFlags = flags;
                BindOfdMount(ofdR, pathPtr);
                {
                    int __vr = fdR; VfsUnlock(__vfsLk);
                    return __vr;
                }
            }
            if ((flags & O_CREAT) != 0)
            {
                int created = RamClient.CreateFileFromUser(rel);
                if (created < 0)
                {
                    int __vr = Capability.Fail(Capability.ENOMEM); VfsUnlock(__vfsLk);
                    return __vr;
                }
                int fdC = AllocFd();
                if (fdC < 0)
                {
                    int __vr = Capability.Fail(allocFdErr); VfsUnlock(__vfsLk);
                    return __vr;
                }
                int ofdC = CurOfd(fdC);
                // New name owns its data (DataIno == created); nlink starts at 1.
                int realC = AcquireInode(BACKEND_RAM, created, 0, MODE_FILE, callerUid);
                if (realC < 0)
                {
                    // no inode slot (every one held open or mapped): undo the fd
                    OfdTable[ofdC].ofdFile = -1;
                    Close(fdC);
                    {
                        int __vr = Capability.Fail(Capability.ENFILE); VfsUnlock(__vfsLk);
                        return __vr;
                    }
                }
                OfdTable[ofdC].ofdBackend = BACKEND_RAM;
                OfdTable[ofdC].ofdFile = realC;
                OfdTable[ofdC].ofdPos = 0;
                OfdTable[ofdC].ofdFlags = flags;
                BindOfdMount(ofdC, pathPtr);
                {
                    int __vr = fdC; VfsUnlock(__vfsLk);
                    return __vr;
                }
            }
            {
                int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
                return __vr;
            }
        }

        // A FAT volume's mount: the root's, or a secondary volume's (/SATA, /NVME)
        int obe = GetMountBackend(mntOpen);
        if (IsFatBe(obe) != 0 && FatClient.ReadyFor(pathPtr) != 0)
        {
            int found = FatClient.LookupFile(pathPtr);   // a directory: the branch below
            // FAT32 integrity hardening: -2 means Lookup hit a
            // structurally corrupt directory entry while resolving pathPtr
            // (bad cluster / size-vs-chain mismatch - see FatClient.FindInDir),
            // not "genuinely doesn't exist" - surface that as EIO rather
            // than silently falling through to ENOENT/O_CREAT below as if
            // the path were merely absent.
            if (found == -2)
            {
                int __vr = Capability.Fail(Capability.EIO); VfsUnlock(__vfsLk);
                return __vr;
            }
            if (found == 0)
            {
                if ((flags & O_DIRECTORY) != 0)
                {
                    int __vr = Capability.Fail(Capability.ENOTDIR); VfsUnlock(__vfsLk);
                    return __vr;
                }
                // another system's empty file (first cluster 0) gets its own
                // cluster first: an inode is keyed by it, and the steps below
                // (EnsureInodeMeta, CheckAccess) would take a failure to get
                // one for "no such file" / EACCES - this keeps its errno
                if (FatClient.GetLastCluster() == 0 && FatClient.Adopt(pathPtr) != 0)
                {
                    VfsUnlock(__vfsLk);
                    return -1;                   // ENOSPC, EROFS, EIO (FatClient.Do)
                }
                // Metadata-only ensure BEFORE CheckAccess, unchanged
                // ordering from before this pass - a brand-new file's first
                // opener must already be recorded as its owner (euid) by the
                // time CheckAccess runs, or that very first write-open would
                // wrongly fail EACCES against the "other" bits default.
                EnsureInodeMeta(pathPtr, 0);
                int want = 4;
                if ((flags & O_WRONLY) != 0 || (flags & O_RDWR) != 0 || (flags & O_TRUNC) != 0)
                    want = 2;
                if ((flags & O_RDWR) != 0)
                    want = 6;
                if (CheckAccess(pathPtr, want) == 0)
                {
                    int __vr = Capability.Fail(Capability.EACCES); VfsUnlock(__vfsLk);
                    return __vr;
                }
                if ((flags & O_TRUNC) != 0)
                {
                    ForgetCached(FatClient.GetLastCluster());   // a truncated FAT file gets a new first cluster
                    // a truncate that failed (EIO, EROFS: the volume read-only
                    // after a failed commit) fails the open: the file was not
                    // emptied, and an fd that reads size 0 over its old bytes
                    // would lie. The errno is the FAT32 server's (FatClient.Do).
                    if (FatClient.Truncate() < 0)
                    {
                        VfsUnlock(__vfsLk);
                        return -1;
                    }
                }
                int fd = AllocFd();
                if (fd < 0)
                {
                    int __vr = Capability.Fail(allocFdErr); VfsUnlock(__vfsLk);
                    return __vr;
                }
                int ofd = CurOfd(fd);
                int cluster = FatClient.GetLastCluster();
                long freshSize = (flags & O_TRUNC) != 0 ? 0 : FatClient.GetLastSize();
                int realIno = AcquireInode(obe, cluster, freshSize, MODE_FILE, callerUid);
                if (realIno < 0)
                {
                    // no inode slot (every one held open or mapped): undo the fd
                    OfdTable[ofd].ofdFile = -1;
                    Close(fd);
                    {
                        int __vr = Capability.Fail(Capability.ENFILE); VfsUnlock(__vfsLk);
                        return __vr;
                    }
                }
                RememberFatDirEntry(realIno);
                // O_TRUNC truncated the FILE: every fd on it sees size 0, also
                // one opened before (AcquireInode keeps a held inode's size)
                if ((flags & O_TRUNC) != 0)
                    InodeTable[realIno].InoSize = 0;
                OfdTable[ofd].ofdBackend = obe;
                OfdTable[ofd].ofdFile = realIno;
                OfdTable[ofd].ofdPos = 0;
                if ((flags & O_APPEND) != 0)
                    OfdTable[ofd].ofdPos = InodeTable[realIno].InoSize;
                OfdTable[ofd].ofdFlags = flags;
                BindOfdMount(ofd, pathPtr);          // its mount is busy while it is open (Unmount)
                {
                    int __vr = fd; VfsUnlock(__vfsLk);
                    return __vr;
                }
            }


            // Open a directory (Lookup matches files only)
            if (FatClient.ResolveDir(pathPtr) == 0)
            {
                if ((flags & O_WRONLY) != 0 || (flags & O_RDWR) != 0 || (flags & O_TRUNC) != 0)
                {
                    int __vr = Capability.Fail(Capability.EISDIR); VfsUnlock(__vfsLk);
                    return __vr;
                }
                if ((flags & O_CREAT) != 0)
                {
                    int __vr = Capability.Fail(Capability.EISDIR); VfsUnlock(__vfsLk);
                    return __vr;
                }
                int fdDir = AllocFd();
                if (fdDir < 0)
                {
                    int __vr = Capability.Fail(allocFdErr); VfsUnlock(__vfsLk);
                    return __vr;
                }
                int ofdDir = CurOfd(fdDir);
                int dirClus = FatClient.GetLastCluster();
                int realInoDir = AcquireInode(obe, dirClus, 0, MODE_DIR, callerUid);
                if (realInoDir < 0)
                {
                    // AllocFd already consumed a slot - close it
                    OfdTable[ofdDir].ofdFile = -1;
                    Close(fdDir);
                    {
                        int __vr = Capability.Fail(Capability.ENFILE); VfsUnlock(__vfsLk);
                        return __vr;
                    }
                }
                OfdTable[ofdDir].ofdBackend = obe;
                OfdTable[ofdDir].ofdFile = realInoDir;
                OfdTable[ofdDir].ofdPos = 0;
                OfdTable[ofdDir].ofdFlags = flags | O_DIRECTORY;
                BindOfdMount(ofdDir, pathPtr);
                {
                    int __vr = fdDir; VfsUnlock(__vfsLk);
                    return __vr;
                }
            }

            if ((flags & O_CREAT) != 0)
            {
                int isNew = 0;
                if (FatClient.Lookup(pathPtr) != 0)
                    isNew = 1;
                if (FatClient.Create(pathPtr) != 0)
                {
                    // a volume that takes no change keeps its own error (EROFS:
                    // another system's volume before `mount`, or a failed commit)
                    int ce = RequestContext.ErrVal[RequestContext.Cur];
                    int __vr = Capability.Fail(ce == M12.Abi.SyscallABI.EROFS ? ce : Capability.EINVAL); VfsUnlock(__vfsLk);
                    return __vr;
                }
                if (isNew != 0)
                {
                    // a new entry: whatever is still keyed on its cluster is stale
                    InvalidateDentry(pathPtr);
                    FreshFatIdentity(FatClient.GetLastCluster());
                }
                EnsureInodeMeta(pathPtr, 0);
                int fd = AllocFd();
                if (fd < 0)
                {
                    int __vr = Capability.Fail(allocFdErr); VfsUnlock(__vfsLk);
                    return __vr;
                }
                int ofd = CurOfd(fd);
                int cluster = FatClient.GetLastCluster();
                int realIno = AcquireInode(obe, cluster, FatClient.GetLastSize(), MODE_FILE, callerUid);
                if (realIno < 0)
                {
                    // no inode slot (every one held open or mapped): undo the fd
                    OfdTable[ofd].ofdFile = -1;
                    Close(fd);
                    {
                        int __vr = Capability.Fail(Capability.ENFILE); VfsUnlock(__vfsLk);
                        return __vr;
                    }
                }
                RememberFatDirEntry(realIno);
                OfdTable[ofd].ofdBackend = obe;
                OfdTable[ofd].ofdFile = realIno;
                OfdTable[ofd].ofdPos = 0;
                OfdTable[ofd].ofdFlags = flags;
                BindOfdMount(ofd, pathPtr);
                {
                    int __vr = fd; VfsUnlock(__vfsLk);
                    return __vr;
                }
            }

            {
                int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
                return __vr;
            }
        }

        // Fallback: tiny RamFS when no disk volume. No permission model here
        // (unchanged from before this pass) - RamFS is the single-user boot
        // fallback, never a CheckAccess-gated path.
        int ino = RamClient.FindByPath(pathPtr);
        if (ino >= 0)
        {
            int fd = AllocFd();
            if (fd < 0)
            {
                int __vr = Capability.Fail(allocFdErr); VfsUnlock(__vfsLk);
                return __vr;
            }
            int ofd = CurOfd(fd);
            int dataKey = RamClient.DataIno(ino);
            if ((flags & O_TRUNC) != 0 && (flags & (O_WRONLY | O_RDWR)) != 0)
                RamClient.Truncate(dataKey);
            long dataLen = RamClient.FileLen(dataKey);
            int realIno = AcquireInode(BACKEND_RAM, dataKey, dataLen, MODE_FILE, callerUid);
            if (realIno < 0)
            {
                // no inode slot (every one held open or mapped): undo the fd
                OfdTable[ofd].ofdFile = -1;
                Close(fd);
                {
                    int __vr = Capability.Fail(Capability.ENFILE); VfsUnlock(__vfsLk);
                    return __vr;
                }
            }
            if ((flags & O_TRUNC) != 0 && (flags & (O_WRONLY | O_RDWR)) != 0)
                InodeTable[realIno].InoSize = 0;
            OfdTable[ofd].ofdBackend = BACKEND_RAM;
            OfdTable[ofd].ofdFile = realIno;
            OfdTable[ofd].ofdPos = 0;
            OfdTable[ofd].ofdFlags = flags;
            BindOfdMount(ofd, pathPtr);
            {
                int __vr = fd; VfsUnlock(__vfsLk);
                return __vr;
            }
        }
        if ((flags & O_CREAT) == 0)
        {
            int __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
        ino = RamClient.CreateFileFromUser(pathPtr);
        if (ino < 0)
        {
            int __vr = Capability.Fail(Capability.ENOMEM); VfsUnlock(__vfsLk);
            return __vr;
        }
        int fd2 = AllocFd();
        if (fd2 < 0)
        {
            int __vr = Capability.Fail(allocFdErr); VfsUnlock(__vfsLk);
            return __vr;
        }
        int ofd2 = CurOfd(fd2);
        // New file: name slot owns data (DataIno == ino).
        int realIno2 = AcquireInode(BACKEND_RAM, ino, 0, MODE_FILE, callerUid);
        if (realIno2 < 0)
        {
            // no inode slot (every one held open or mapped): undo the fd
            OfdTable[ofd2].ofdFile = -1;
            Close(fd2);
            {
                int __vr = Capability.Fail(Capability.ENFILE); VfsUnlock(__vfsLk);
                return __vr;
            }
        }
        OfdTable[ofd2].ofdBackend = BACKEND_RAM;
        OfdTable[ofd2].ofdFile = realIno2;
        OfdTable[ofd2].ofdPos = 0;
        OfdTable[ofd2].ofdFlags = flags;
        BindOfdMount(ofd2, pathPtr);
        {
            int __vr = fd2; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    // Width policy: file offsets and sizes are `long` everywhere inside
    // VFS/FAT32 (a FAT32 file spans 0..4GiB-1, see FatClient.MaxFileSize).
    // Narrowing happens only at the syscall boundary, and never silently:
    // the 32-bit SYS_LSEEK passes maxPos = int.MaxValue and gets EOVERFLOW
    // (position unchanged) instead of a truncated - possibly negative,
    // i.e. error-looking - value; SYS_LSEEK64 passes long.MaxValue and
    // moves full 64-bit offsets through a user pointer.
    public static long Lseek(int fd, long offset, int whence, long maxPos)
    {
        int __vfsLk = VfsLock();

        int ofd = CurOfd(fd);
        if (ofd < 0)
        {
            long __vr = Capability.Fail(Capability.EBADF); VfsUnlock(__vfsLk);
            return __vr;
        }
        int be = OfdTable[ofd].ofdBackend;
        if (be == BACKEND_PIPE_R || be == BACKEND_PIPE_W || be == BACKEND_TTY_S || be == BACKEND_TTY_M || be == BACKEND_SOCK)
        {
            long __vr = Capability.Fail(Capability.ESPIPE); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (be == BACKEND_DEV)
        {
            VfsUnlock(__vfsLk);
            return 0;                       // a memory device: always at 0 (Linux)
        }

        // Both backends now read the same canonical InodeTable.InoSize
        // (no more FAT-caches-in-OFD vs RAM-reads-RamFS-live asymmetry).
        long size = 0;
        int ino = OfdTable[ofd].ofdFile;
        if (ino >= 0 && ino < InodeCap)
            size = InodeTable[ino].InoSize;

        long pos = OfdTable[ofd].ofdPos;
        if (whence == SEEK_SET)
            pos = offset;
        else if (whence == SEEK_CUR)
            pos = pos + offset;
        else if (whence == SEEK_END)
            pos = size + offset;
        else
        {
            long __vr = Capability.Fail(Capability.EINVAL); VfsUnlock(__vfsLk);
            return __vr;
        }

        if (pos < 0)
        {
            long __vr = Capability.Fail(Capability.EINVAL); VfsUnlock(__vfsLk);
            return __vr;
        }
        // A position past the end is legal (POSIX): a read there returns 0,
        // a write there leaves a gap that reads as zeros. Linkers and
        // assemblers (BFD) seek past the end while laying out a file.
        if (pos > maxPos)
        {
            long __vr = Capability.Fail(Capability.EOVERFLOW); VfsUnlock(__vfsLk);
            return __vr;
        }
        OfdTable[ofd].ofdPos = pos;
        {
            long __vr = pos; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    /// <summary>
    /// Return file size for open fd, or -1. A pipe fd is NOT rejected
    /// here the way Lseek rejects it - Lseek's ESPIPE is correct (a pipe
    /// genuinely has no seekable position), but real POSIX fstat() on a
    /// pipe succeeds, reporting the current buffered byte count as
    /// st_size (this kernel's Fstat exposes only a raw size, no fuller
    /// stat struct, so that's the one field there is to report) - failing
    /// it with ESPIPE (as this used to, copy-pasted from Lseek's own
    /// check) was itself the "pipe/inode inconsistency": any caller doing
    /// a generic fstat-then-decide on an arbitrary fd (not specifically
    /// expecting a pipe) got an error a real OS would never produce here.
    /// </summary>
    public static long Fstat(int fd)
    {
        int __vfsLk = VfsLock();

        int ofd = CurOfd(fd);
        if (ofd < 0)
        {
            long __vr = Capability.Fail(Capability.EBADF); VfsUnlock(__vfsLk);
            return __vr;
        }
        int be = OfdTable[ofd].ofdBackend;
        if (be == BACKEND_TTY_S || be == BACKEND_TTY_M || be == BACKEND_DEV || be == BACKEND_SOCK)
        {
            VfsUnlock(__vfsLk);
            return 0;                       // a terminal / memory device: no size
        }
        if (be == BACKEND_PIPE_R || be == BACKEND_PIPE_W)
        {
            int slot = OfdTable[ofd].ofdFile;
            if (slot < 0 || slot >= PipeCap)
            {
                long __vr = Capability.Fail(Capability.EBADF); VfsUnlock(__vfsLk);
                return __vr;
            }
            {
                long __vr = PipeTable[slot].pipeCount; VfsUnlock(__vfsLk);
                return __vr;
            }
        }
        int ino = OfdTable[ofd].ofdFile;
        if (ino < 0 || ino >= InodeCap)
        {
            long __vr = Capability.Fail(Capability.EBADF); VfsUnlock(__vfsLk);
            return __vr;
        }
        {
            long __vr = InodeTable[ino].InoSize; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    /// <summary>
    /// Return file size for path. Prefers live InodeTable size when the
    /// path resolves to a known (backend,key); otherwise falls back to
    /// backend Lookup. -1 on error.
    /// </summary>
    public static long Stat(nint pathPtr)
    {
        int __vfsLk = VfsLock();

        if (UserAccess.IsValidUserCString(pathPtr) == 0)
        {
            long __vr = Capability.Fail(Capability.EFAULT); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (DevIsPath(pathPtr) != 0)
        {
            VfsUnlock(__vfsLk);
            return 0;                       // a memory device exists, size 0
        }

        if (ResolvePathIdentity(pathPtr) == 0)
        {
            int mi = FindInode(lastInoBackend, lastInoKey);
            if (mi < 0)
                mi = MetaOfResolved(pathPtr);
            if (mi >= 0)
            {
                // Prefer canonical size when any fd holds this inode open
                // (InoRefcount>0) or size was ever materialized.
                if (InodeTable[mi].InoRefcount > 0 || InodeTable[mi].InoSize > 0)
                {
                    long __vr = InodeTable[mi].InoSize; VfsUnlock(__vfsLk);
                    return __vr;
                }
                // Metadata-only: refresh from backend once.
                if (IsFatBe(lastInoBackend) != 0 && FatClient.ReadyFor(pathPtr) != 0)
                {
                    if (FatClient.Lookup(pathPtr) == 0)
                    {
                        InodeTable[mi].InoSize = FatClient.GetLastSize();
                        {
                            long __vr = InodeTable[mi].InoSize; VfsUnlock(__vfsLk);
                            return __vr;
                        }
                    }
                }
                if (lastInoBackend == BACKEND_RAM)
                {
                    int key = lastInoKey;
                    if (key >= 0 && key < RamClient.MAX_FILES)
                    {
                        InodeTable[mi].InoSize = RamClient.FileLen(key);
                        {
                            long __vr = InodeTable[mi].InoSize; VfsUnlock(__vfsLk);
                            return __vr;
                        }
                    }
                }
                {
                    long __vr = InodeTable[mi].InoSize; VfsUnlock(__vfsLk);
                    return __vr;
                }
            }
        }

        // A path under a RamFS mount that ResolvePathIdentity did not find
        // there does not exist: the volume below the mount point is hidden.
        // (The lookups below took the whole path on the FAT volume - stat
        // of a name under /TMP saw the volume's file the mount hides.)
        int smnt = FindMount(pathPtr);
        if (smnt != RootMount && GetMountBackend(smnt) == BACKEND_RAM)
        {
            long __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
        if (FatClient.ReadyFor(pathPtr) != 0)
        {
            int found = FatClient.Lookup(pathPtr);
            if (found == -2)
            {
                long __vr = Capability.Fail(Capability.EIO); VfsUnlock(__vfsLk);
                return __vr;
            }
            if (found == 0)
            {
                long __vr = FatClient.GetLastSize(); VfsUnlock(__vfsLk);
                return __vr;
            }
        }
        // RamFS flat path
        int rs = RamClient.FindByPath(pathPtr);
        if (rs >= 0)
        {
            int data = RamClient.DataIno(rs);
            {
                long __vr = RamClient.FileLen(data); VfsUnlock(__vfsLk);
                return __vr;
            }
        }
        {
            long __vr = Capability.Fail(Capability.ENOENT); VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    public static int Close(int fd)
    {
        int __vfsLk = VfsLock();

        int pid = Process.GetCurrentId();
        int ofd = OfdOf(pid, fd);
        if (ofd < 0)
        {
            int __vr = Capability.Fail(Capability.EBADF); VfsUnlock(__vfsLk);
            return __vr;
        }
        FdSet(FdSlotIndex(pid, fd), -1);
        ReleaseOfd(ofd);
        {
            int __vr = 0; VfsUnlock(__vfsLk);
            return __vr;
        }
    }

    /// <summary>Write one byte to an open fd (pipe write or FAT). Kernel-side.</summary>
    public static int WriteFdChar(int fd, int ch)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return -1;
        int be = OfdTable[ofd].ofdBackend;
        if (be == BACKEND_PIPE_W)
        {
            int slot = OfdTable[ofd].ofdFile;
            return PipeWriteChar(slot, ch);
        }
        if (be == BACKEND_TTY_S || be == BACKEND_TTY_M)
            return TtyPutChar(ofd, ch);
        if (be == BACKEND_DEV)
            return DevWrite(ofd, 1);
        if (IsFatBe(be) != 0)
        {
            // single-byte write at fdPos: not supported here (needs a user buffer)
            return -1;
        }
        return -1;
    }

    /// <summary>Write NUL-terminated user C string to stdout fd 1. Returns bytes or -1.</summary>
    public static int WriteStdoutCString(long pathPtr)
    {
        if (HasStdout() == 0)
            return -1;
        // Validated as a C string by the dispatcher (PTR_CSTRING).
        int n = UserCopy.StrLenUser(pathPtr);
        if (n < 0)
            return Capability.Fail(Capability.EFAULT);
        if (n == 0)
            return 0;
        return Write(1, pathPtr, n);
    }

    public static int WriteStdoutChar(int ch)
    {
        if (HasStdout() == 0)
            return -1;
        return WriteFdChar(1, ch);
    }

    public static int WriteStderrCString(long pathPtr)
    {
        if (HasStderr() == 0)
            return -1;
        // Validated as a C string by the dispatcher (PTR_CSTRING).
        int n = UserCopy.StrLenUser(pathPtr);
        if (n < 0)
            return Capability.Fail(Capability.EFAULT);
        if (n == 0)
            return 0;
        return Write(2, pathPtr, n);
    }

    public static int WriteStderrChar(int ch)
    {
        if (HasStderr() == 0)
            return -1;
        return WriteFdChar(2, ch);
    }

    public static int Read(int fd, long bufPtr, int len)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        // Contract (docs/EN/VFSContract.md): an fd not open for reading - a
        // pipe's write end, an O_WRONLY file - is EBADF (a pipe's write end
        // used to fall through to the inode path below with a PIPE index
        // as its inode); a directory is EISDIR; len < 0 is EINVAL.
        int rbe = OfdTable[ofd].ofdBackend;
        int rfl = OfdTable[ofd].ofdFlags;
        if (rbe == BACKEND_PIPE_W)
            return Capability.Fail(Capability.EBADF);
        if (rbe != BACKEND_PIPE_R)
        {
            if ((rfl & O_DIRECTORY) != 0)
                return Capability.Fail(Capability.EISDIR);
            if ((rfl & O_WRONLY) != 0 && (rfl & O_RDWR) == 0)
                return Capability.Fail(Capability.EBADF);
        }
        if (len < 0)
            return Capability.Fail(Capability.EINVAL);
        if (len == 0)
            return 0;
        // SECURITY: Read() writes file data INTO bufPtr - requires
        // Writable. (The FAT branch below is separately, correctly,
        // re-checked inside FatClient.ReadAt - this top-level check is what
        // protects the RamFS and pipe branches, which have no check of
        // their own.)
        if (UserAccess.IsValidUserBufferForWrite(bufPtr, len) == 0)
            return Capability.Fail(Capability.EFAULT);

        if (OfdTable[ofd].ofdBackend == BACKEND_PIPE_R)
            return PipeRead(OfdTable[ofd].ofdFile, bufPtr, len);
        if (rbe == BACKEND_TTY_S || rbe == BACKEND_TTY_M)
            return TtyRead(ofd, bufPtr, len);
        if (rbe == BACKEND_DEV)
            return DevRead(ofd, bufPtr, len);
        if (rbe == BACKEND_SOCK)
            return SockReadFd(fd, OfdTable[ofd].ofdFile, bufPtr, len);

        // Real Inode layer: ofdFile is now an InodeTable index for
        // both remaining backends - InoKey is the real backend-specific
        // identity (FAT cluster / RamFS slot) IFileSystem.ReadAt expects,
        // InoSize is the single canonical size (no more FAT-caches-in-OFD
        // vs RAM-reads-live-from-RamFS asymmetry the old code had).
        int realIno = OfdTable[ofd].ofdFile;
        int backendKey = InodeTable[realIno].InoKey;
        long backendSize = InodeTable[realIno].InoSize;
        int isFat = FatOn(OfdTable[ofd].ofdBackend);
        IFileSystem backend = isFat != 0 ? FatBackend : RamBackend;
        // FAT32 integrity hardening: see Write()'s identical
        // bracketing - ReadAt's own chain walk can likewise stop early on a
        // detected loop/traversal overrun and return a plausible-looking
        // short read instead of the corruption it actually is.
        if (isFat != 0)
            FatClient.ClearCorrupt();
        long readAt = OfdTable[ofd].ofdPos;
        int n = backend.ReadAt(backendKey, backendSize, readAt, bufPtr, len);
        if (n > 0)
            OfdTable[ofd].ofdPos = OfdTable[ofd].ofdPos + n;
        // a mapped file: cached pages are newer than the disk (one cache)
        if (n > 0 && isFat != 0 && InodeTable[realIno].InoMapped != 0)
            PageCacheIo(M12.Abi.SyscallABI.VOP_PCREAD, backendKey, readAt, n, bufPtr);
        if (isFat != 0 && FatClient.WasCorrupt() != 0)
            return Capability.Fail(Capability.EIO);
        return n;
    }

    /// <summary>pread: Read at `offset` without moving the file's own
    /// offset (pread64, and the kernel's file mappings). ESPIPE on a pipe or
    /// terminal; EINVAL for a negative offset.</summary>
    /// <summary>pwrite: Write at `offset` without moving the file's own
    /// offset (LAL pwrite64, SYS_PWRITE). ESPIPE on a pipe or terminal;
    /// EINVAL for a negative offset.</summary>
    public static int PWrite(int fd, long bufPtr, int len, long offset)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        int be = OfdTable[ofd].ofdBackend;
        if (be == BACKEND_PIPE_R || be == BACKEND_PIPE_W || be == BACKEND_TTY_S || be == BACKEND_TTY_M || be == BACKEND_SOCK)
            return Capability.Fail(Capability.ESPIPE);
        if (offset < 0)
            return Capability.Fail(Capability.EINVAL);
        long saved = OfdTable[ofd].ofdPos;
        OfdTable[ofd].ofdPos = offset;
        int n = Write(fd, bufPtr, len);
        OfdTable[ofd].ofdPos = saved;
        return n;
    }

    public static int PRead(int fd, long bufPtr, int len, long offset)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        int be = OfdTable[ofd].ofdBackend;
        if (be == BACKEND_PIPE_R || be == BACKEND_PIPE_W || be == BACKEND_TTY_S || be == BACKEND_TTY_M || be == BACKEND_SOCK)
            return Capability.Fail(Capability.ESPIPE);
        if (offset < 0)
            return Capability.Fail(Capability.EINVAL);
        int n = -1;
        if (PReadMapFill != 0)
            n = MapFromCache(ofd, bufPtr, len, offset);
        if (n < 0)
        {
            long saved = OfdTable[ofd].ofdPos;
            OfdTable[ofd].ofdPos = offset;
            n = Read(fd, bufPtr, len);
            OfdTable[ofd].ofdPos = saved;
        }
        // the file's identity for the kernel's page cache (a MAP_SHARED mapping
        // is filled by this read): backend << 28 | key, bit 27 = open for
        // writing. FAT only (its key, the first cluster, names the file for
        // write-back - WriteBack below); others 0 = not shareable.
        RequestContext.ReplyAux = 0;
        int ino = OfdTable[ofd].ofdFile;
        if (be == BACKEND_FAT && ino >= 0 && ino < InodeCap && InodeTable[ino].InoKey > 0 && InodeTable[ino].InoKey < 0x08000000)
        {
            int aux = (BACKEND_FAT << 28) | InodeTable[ino].InoKey;
            InodeTable[ino].InoMapped = 1;     // read() / write() meet the cache from now on
            if ((OfdTable[ofd].ofdFlags & (O_WRONLY | O_RDWR)) != 0)
                aux = aux | 0x08000000;
            RequestContext.ReplyAux = aux;
        }
        return n;
    }

    /// <summary>1 while the SYS_PREAD being served fills a private file
    /// mapping (VR_X1 = PREAD_MAPFILL; VFSServer).</summary>
    public static int PReadMapFill;

    // A private file mapping's fill: if the kernel's page cache has every page
    // of the range, it maps those frames (VOP_PCMAP, copy-on-write) - the
    // bytes read() would have put there - and nothing is read: the count;
    // -1 to read as usual (not a FAT file, not all cached, read access
    // refused). ld.so's mappings of a library, every program start.
    private static int MapFromCache(int ofd, long bufPtr, int len, long offset)
    {
        if (OfdTable[ofd].ofdBackend != BACKEND_FAT || len <= 0)
            return -1;
        int rfl = OfdTable[ofd].ofdFlags;
        if (((rfl & O_WRONLY) != 0 && (rfl & O_RDWR) == 0) || (rfl & O_DIRECTORY) != 0)
            return -1;                                 // Read() refuses these: so does this
        int ino = OfdTable[ofd].ofdFile;
        if (ino < 0 || ino >= InodeCap)
            return -1;
        int key = InodeTable[ino].InoKey;
        long size = InodeTable[ino].InoSize;
        if (key <= 0 || key >= 0x08000000 || offset >= size || InodeTable[ino].InoMapped == 0)
            return -1;
        long left = size - offset;
        int n = len;
        if (left < n)
            n = (int)left;
        if (offset + n > 0x7FFFFFFFL)
            return -1;                                 // the page cache knows the first 2 GiB of a file (PageCacheIo)
        int pid = RequestContext.Cur;
        if (FsShim.Op(M12.Abi.SyscallABI.VOP_PCMAP, pid, RequestContext.Seq[pid], FatIdent(key), (int)offset, n, bufPtr) != 1)
            return -1;
        return n;
    }

    // the identity the kernel's page cache knows a FAT file by
    private static int FatIdent(int key)
    {
        return (BACKEND_FAT << 28) | (key & 0x07FFFFFF);
    }

    // VOP_PCREAD / VOP_PCWRITE for the current request's client
    private static void PageCacheIo(int op, int key, long off, int len, long buf)
    {
        if (key <= 0 || off > 0x7FFFFFFFL)
            return;
        int pid = RequestContext.Cur;
        FsShim.Op(op, pid, RequestContext.Seq[pid], FatIdent(key), (int)off, len, buf);
    }

    /// <summary>ForgetCached for the FAT file at path (if it exists).</summary>
    public static void ForgetCachedPath(nint pathPtr)
    {
        if (FatClient.ReadyFor(pathPtr) != 0 && FatClient.Lookup(pathPtr) == 0)
            ForgetCached(FatClient.GetLastCluster());
    }

    /// <summary>FAT file with first cluster key is gone or emptied: the
    /// kernel's cached pages of it are dropped (VOP_PCFORGET).</summary>
    public static void ForgetCached(int key)
    {
        // the root volume's only (FatIdent): a secondary volume's file is never cached
        // (ReplyAux 0), and its cluster number names another root file
        if (key > 0 && FatClient.Cur == 0)
            FsShim.Op(M12.Abi.SyscallABI.VOP_PCFORGET, 0, 0, FatIdent(key), 0, 0, 0);
    }

    private static nint wbBuf;

    /// <summary>VK_WRITEBACK / SYS_MSYNC: write every dirty MAP_SHARED file
    /// page the kernel's page cache holds (of file `only`, 0 = all) back to
    /// its file, by the file's identity - no fd needed (the mapping may have
    /// outlived it). Within the file's known size: a mapping never grows a
    /// file. Returns the pages written; a page whose write fails stays dirty
    /// (and the loop stops, so it is not retried forever).</summary>
    public static int WriteBack(int only)
    {
        if (wbBuf == 0)
            wbBuf = FsMem.AllocBytes(16 + 4096);
        int written = 0;
        while (true)
        {
            // a token, 0 = nothing dirty left, negative = the kernel could not
            // hand the page over: it stays dirty and msync must not succeed
            int e = FsShim.Op(M12.Abi.SyscallABI.VOP_WBNEXT, 0, 0, only, wbBuf, 0, 0);
            if (e == 0)
                break;
            if (e < 0)
                return Capability.Fail(Capability.EIO);
            int id = FsMem.ReadU32(wbBuf);
            long off = (long)FsMem.ReadU32(wbBuf + 4) * 4096;
            int n = FsMem.ReadU32(wbBuf + 8);
            int ok = 0;
            if ((n & 0x20000000) != 0)
            {
                // an injected delay (PI_PC_SLOW): the page is written later than
                // it was copied - a write meanwhile must keep it dirty (`test cmap`)
                n = n & ~0x20000000;
                Sys.Sleep(100);
            }
            if ((n & 0x40000000) != 0)
                ok = 0;                               // an injected failure (PI_PC_FAULT): not written
            else if ((id >> 28) == BACKEND_FAT && FatOn(BACKEND_FAT) != 0 && FatClient.IsReady() != 0)
            {
                int lk = VfsLock();
                FatClient.Use(0);                     // the cache holds the root volume's files only
                FatClient.SetTarget(id & 0x07FFFFFF, off + n);   // in place: no size change, no directory update
                if (FatClient.WriteAtLocal(off, wbBuf + 16, n) == n)
                    ok = 1;
                VfsUnlock(lk);
            }
            FsShim.Op(M12.Abi.SyscallABI.VOP_WBDONE, 0, 0, e, ok, 0, 0);
            if (ok == 0)
                return Capability.Fail(Capability.EIO);
            written = written + 1;
        }
        return written;
    }

    public static int Write(int fd, long bufPtr, int len)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        int rawFile = OfdTable[ofd].ofdFile;
        // Contract: not open for writing (a pipe's read end, an O_RDONLY
        // file) is EBADF, as POSIX has it; a directory is EISDIR; len < 0 is
        // EINVAL.
        int wbe = OfdTable[ofd].ofdBackend;
        int wfl = OfdTable[ofd].ofdFlags;
        if (wbe == BACKEND_PIPE_R)
            return Capability.Fail(Capability.EBADF);
        if (wbe != BACKEND_PIPE_W)
        {
            if ((wfl & O_DIRECTORY) != 0)
                return Capability.Fail(Capability.EISDIR);
            if ((wfl & (O_WRONLY | O_RDWR)) == 0)
                return Capability.Fail(Capability.EBADF);
        }
        if (len < 0)
            return Capability.Fail(Capability.EINVAL);
        if (len == 0)
            return 0;
        if (OfdTable[ofd].ofdBackend == BACKEND_PIPE_W)
        {
            if (UserAccess.IsValidUserBuffer(bufPtr, len) == 0)
                return Capability.Fail(Capability.EFAULT);
            return PipeWrite(rawFile, bufPtr, len);
        }
        if (wbe == BACKEND_TTY_S || wbe == BACKEND_TTY_M)
        {
            if (UserAccess.IsValidUserBuffer(bufPtr, len) == 0)
                return Capability.Fail(Capability.EFAULT);
            return TtyWrite(ofd, bufPtr, len);
        }
        if (wbe == BACKEND_DEV)
            return DevWrite(ofd, len);
        if (wbe == BACKEND_SOCK)
            return SockWriteFd(fd, rawFile, bufPtr, len);

        // A file: rawFile is an InodeTable index - InoKey is the backend's
        // identity IFileSystem.WriteAt expects. The size lives in the inode
        // (InoSize), so every other fd of the same file sees it at once.
        int realIno = rawFile;
        if (FatOn(OfdTable[ofd].ofdBackend) != 0)
        {
            int flagsFat = OfdTable[ofd].ofdFlags;
            // FAT32 integrity hardening: WriteAt's own chain walk
            // (EnsureClusterAt) can hit a detected loop/traversal overrun
            // partway through and simply stop, returning however many
            // bytes it managed before that - a legitimate-looking partial
            // write, not the corruption signal it actually is. Bracketing
            // with Clear/WasCorrupt is the one place that turns that back
            // into a real EIO instead of a silently-short write.
            FatClient.ClearCorrupt();
            // The size update goes to the directory entry recorded at open
            // (RememberFatDirEntry), not whatever FAT32 looked up last.
            FatClient.SetTarget(InodeTable[realIno].InoKey, InodeTable[realIno].InoSize);
            // O_APPEND (POSIX): every write goes to the current end, not
            // only the first one after open (also what fcntl F_SETFL toggles)
            if ((flagsFat & O_APPEND) != 0)
                OfdTable[ofd].ofdPos = InodeTable[realIno].InoSize;
            FatClient.SetTargetDir(InodeTable[realIno].InoDirLba, InodeTable[realIno].InoDirOff);
            long writeAt = OfdTable[ofd].ofdPos;
            int nFat = FatClient.WriteAt(writeAt, bufPtr, len);
            // a mapped file: its cached pages take the bytes too (one cache)
            if (nFat > 0 && InodeTable[realIno].InoMapped != 0)
                PageCacheIo(M12.Abi.SyscallABI.VOP_PCWRITE, InodeTable[realIno].InoKey, writeAt, nFat, bufPtr);
            if (nFat > 0)
            {
                OfdTable[ofd].ofdPos = OfdTable[ofd].ofdPos + nFat;
                if (OfdTable[ofd].ofdPos > InodeTable[realIno].InoSize)
                    InodeTable[realIno].InoSize = OfdTable[ofd].ofdPos;
                InodeTable[realIno].InoMtime = NowEpoch();
            }
            if (FatClient.WasCorrupt() != 0)
                return Capability.Fail(Capability.EIO);
            return nFat;
        }
        if (UserAccess.IsValidUserBuffer(bufPtr, len) == 0)
            return Capability.Fail(Capability.EFAULT);

        // RamFS: RamBackend copies the bytes and updates its own file length
        // (the size argument is unused for RAM); the inode's InoSize is kept
        // in step, so size handling is the same for both backends.
        int flags = OfdTable[ofd].ofdFlags;
        if ((flags & O_APPEND) != 0)
            OfdTable[ofd].ofdPos = InodeTable[realIno].InoSize;
        int n = RamBackend.WriteAt(InodeTable[realIno].InoKey, 0, OfdTable[ofd].ofdPos, bufPtr, len);
        if (n <= 0)
            return n;                            // an error (EFBIG, ENOSPC, ...) moves nothing
        OfdTable[ofd].ofdPos = OfdTable[ofd].ofdPos + n;
        if (OfdTable[ofd].ofdPos > InodeTable[realIno].InoSize)
            InodeTable[realIno].InoSize = OfdTable[ofd].ofdPos;
        InodeTable[realIno].InoMtime = NowEpoch();
        return n;
    }
}
