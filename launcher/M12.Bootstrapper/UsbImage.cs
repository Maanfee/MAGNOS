using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace M12.Bootstrapper
{
    /// <summary>A USB disk as Windows sees it (\\.\PhysicalDriveN).</summary>
    internal sealed record UsbDisk(int Number, string Name, string Serial, long Size, int SectorSize, string Letters)
    {
        /// <summary>Compared again by the elevated writer: disk numbers are
        /// reused when disks are unplugged and plugged.</summary>
        public string Identity => $"{Name}|{Serial}|{Size}";

        public override string ToString() =>
            FormattableString.Invariant($"{Name} - {Size / 1e9:F1} GB") + $"{(Letters.Length > 0 ? $" ({Letters})" : "")} - disk {Number}";
    }

    /// <summary>
    /// Writes the Magnos boot image (bin\magnos-usb.img: the disk.img build.sh
    /// makes, copied after each build) to a USB disk, sector by sector.
    ///
    /// Raw disk writes need administrator rights. Only the write runs with
    /// them: DialogWriteToUSB starts this exe again ("--write-usb", a UAC
    /// prompt), and that process reports its progress over a named pipe, a line
    /// each: "P permille", "S status", then "D" (done) or "E error".
    /// </summary>
    internal static class UsbImage
    {
        public const string FileName = "magnos-usb.img";
        public const string WriteSwitch = "--write-usb";

        private const int Chunk = 1 << 20;

        public static string ImagePath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);

        /// <summary>null, or why this file is not the bootable image (the checks of build/run.sh).</summary>
        public static string? CheckImage(string path)
        {
            if (!File.Exists(path))
                return $"{path} not found. Build the system first (Build and Run): the image is copied there after the build.";
            using FileStream f = File.OpenRead(path);
            byte[] head = new byte[1024];
            if (f.Length < 32 << 20 || f.Length % 512 != 0 || f.ReadAtLeast(head, 1024, false) != 1024
                || head[510] != 0x55 || head[511] != 0xAA || head[450] != 0xEE
                || Encoding.ASCII.GetString(head, 512, 8) != "EFI PART")
                return $"{path} is not a bootable Magnos image (GPT). Build the system again.";
            return null;
        }

        #region - The disks -

        /// <summary>The USB disks that may be written: never the disk Windows
        /// runs from or the one that holds the image. Needs no extra rights.</summary>
        public static List<UsbDisk> List(string imagePath)
        {
            var keep = new HashSet<int>();
            foreach (string p in new[] { Environment.SystemDirectory, imagePath })
                keep.UnionWith(DisksOfVolume(@"\\.\" + Path.GetPathRoot(Path.GetFullPath(p))!.TrimEnd('\\')));

            var disks = new List<UsbDisk>();
            List<(string Path, string Letters, List<int> Disks)>? volumes = null;
            for (int n = 0; n < 64; n++)
            {
                if (keep.Contains(n))
                    continue;
                using SafeFileHandle h = CreateFile($@"\\.\PhysicalDrive{n}", 0, 3, 0, 3, 0, 0);
                byte[] d = new byte[1024], g = new byte[256];
                if (h.IsInvalid
                    || !Control(h, IOCTL_STORAGE_QUERY_PROPERTY, new byte[12], d)
                    || BitConverter.ToInt32(d, 28) != BusTypeUsb
                    || !Control(h, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, g))     // a card reader without a card
                    continue;
                volumes ??= Volumes();
                string letters = string.Join(" ", volumes.Where(v => v.Disks.Contains(n) && v.Letters.Length > 0).Select(v => v.Letters));
                string name = $"{Text(d, 12)} {Text(d, 16)}".Trim();
                disks.Add(new UsbDisk(n, name.Length > 0 ? name : "USB disk", Text(d, 24),
                    BitConverter.ToInt64(g, 24), BitConverter.ToInt32(g, 20), letters));
            }
            return disks;
        }

        // a string of STORAGE_DEVICE_DESCRIPTOR: its offset is at `field`, 0 = none
        private static string Text(byte[] d, int field)
        {
            int at = BitConverter.ToInt32(d, field);
            if (at <= 0 || at >= d.Length)
                return "";
            int end = Array.IndexOf(d, (byte)0, at);
            return Encoding.ASCII.GetString(d, at, (end < 0 ? d.Length : end) - at).Trim();
        }

        private static List<int> DisksOfVolume(string device)
        {
            var disks = new List<int>();
            using SafeFileHandle h = CreateFile(device, 0, 3, 0, 3, 0, 0);
            byte[] x = new byte[1024];
            if (!h.IsInvalid && Control(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, x))
                for (int i = 0; i < BitConverter.ToInt32(x, 0) && 8 + i * 24 < x.Length; i++)
                    disks.Add(BitConverter.ToInt32(x, 8 + i * 24));
            return disks;
        }

        // every volume, also those without a letter (an EFI System Partition)
        private static List<(string Path, string Letters, List<int> Disks)> Volumes()
        {
            var list = new List<(string, string, List<int>)>();
            char[] name = new char[260], paths = new char[1024];
            IntPtr find = FindFirstVolume(name, name.Length);
            if (find == -1)
                return list;
            do
            {
                string volume = new string(name, 0, Array.IndexOf(name, '\0'));     // \\?\Volume{...}\
                string letters = GetVolumePathNamesForVolumeName(volume, paths, paths.Length, out int n) && n > 1
                    ? string.Join(" ", new string(paths, 0, n).Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimEnd('\\')))
                    : "";
                string device = volume.TrimEnd('\\');
                list.Add((device, letters, DisksOfVolume(device)));
            } while (FindNextVolume(find, name, name.Length));
            FindVolumeClose(find);
            return list;
        }

        #endregion

        #region - The writer (elevated) -

        /// <summary>"--write-usb pipe disk identity image".</summary>
        public static int RunWriter(string[] args)
        {
            if (args.Length != 5)
                return 2;
            using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.Out);
            pipe.Connect(10000);
            using var report = new StreamWriter(pipe) { AutoFlush = true };
            // the dialog may be gone (its process killed): the write is finished anyway
            void Say(string line) { try { report.WriteLine(line); } catch (IOException) { } }
            try
            {
                WriteDisk(int.Parse(args[2]), args[3], args[4], Say);
                Say("D");
                return 0;
            }
            catch (Exception ex)
            {
                Say("E " + ex.Message.ReplaceLineEndings(" "));
                return 1;
            }
        }

        private static void WriteDisk(int number, string identity, string image, Action<string> say)
        {
            if (CheckImage(image) is string bad)
                throw new IOException(bad);
            // the same rules as the list, once more: USB, not Windows' disk, still the chosen one
            UsbDisk disk = List(image).Find(d => d.Number == number && d.Identity == identity)
                ?? throw new IOException($"Disk {number} is not the selected USB disk any more. Select it again.");
            using SafeFileHandle src = File.OpenHandle(image);
            long length = RandomAccess.GetLength(src);
            if (disk.SectorSize != 512)
                throw new IOException($"The disk has {disk.SectorSize}-byte sectors; the image needs 512.");
            if (disk.Size < length)
                throw new IOException($"The disk is too small: the image is {length >> 20} MB.");

            var locks = new List<SafeFileHandle>();
            try
            {
                // Windows refuses raw writes inside a mounted volume: lock and
                // dismount every one on the disk, and hold them to the end
                say("S Locking the disk...");
                foreach (var v in Volumes().Where(v => v.Disks.Contains(number)))
                {
                    SafeFileHandle h = CreateFile(v.Path, GENERIC_READ | GENERIC_WRITE, 3, 0, 3, 0, 0);
                    locks.Add(h);
                    bool locked = false;
                    for (int i = 0; i < 25 && !h.IsInvalid && !locked; i++)
                        if (!(locked = Control(h, FSCTL_LOCK_VOLUME, null, null)))
                            Thread.Sleep(200);
                    if (!locked)
                        throw new IOException($"The disk{(v.Letters.Length > 0 ? $" ({v.Letters})" : "")} is in use. Close the windows and programs that use it and try again.");
                    if (!Control(h, FSCTL_DISMOUNT_VOLUME, null, null))
                        throw new Win32Exception();
                }
                using SafeFileHandle dst = CreateFile($@"\\.\PhysicalDrive{number}", GENERIC_READ | GENERIC_WRITE, 3, 0, 3, 0, 0);
                if (dst.IsInvalid)
                    throw new Win32Exception();
                Copy(src, dst, length, say);
                Control(dst, IOCTL_DISK_UPDATE_PROPERTIES, null, null);     // Windows reads the new partition table
            }
            finally
            {
                foreach (SafeFileHandle h in locks)
                    h.Dispose();
            }
        }

        /// <summary>Writes the image, then reads all of it back and compares.
        /// The first MiB (the partition table) is zeroed first and written last:
        /// a write that stops half way leaves a blank disk, not a broken system
        /// that still looks bootable.</summary>
        internal static void Copy(SafeFileHandle src, SafeFileHandle dst, long length, Action<string> say)
        {
            byte[] a = new byte[Chunk], b = new byte[Chunk];
            int permille = -1;
            void Progress(long done)
            {
                int p = (int)(done * 1000 / (2 * length));
                if (p != permille)
                    say($"P {permille = p}");
            }

            say("S Writing...");
            Transfer(dst, 0, b, Chunk, write: true);
            for (long at = Chunk; at < length; at += Chunk)
            {
                int n = ReadImage(src, a, at, length);
                Transfer(dst, at, a, n, write: true);
                Progress(at + n);
            }
            Transfer(dst, 0, a, ReadImage(src, a, 0, length), write: true);
            if (!FlushFileBuffers(dst))
                throw new Win32Exception();

            say("S Verifying...");
            for (long at = 0; at < length; at += Chunk)
            {
                int n = ReadImage(src, a, at, length);
                Transfer(dst, at, b, n, write: false);
                if (!a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n)))
                    throw new IOException($"Verification failed: the disk does not hold what was written (at {at >> 20} MB). The disk may be faulty.");
                Progress(length + at + n);
            }
        }

        private static int ReadImage(SafeFileHandle src, byte[] buf, long at, long length)
        {
            int want = (int)Math.Min(Chunk, length - at), got = 0;
            while (got < want)
            {
                int n = RandomAccess.Read(src, buf.AsSpan(got, want - got), at + got);
                if (n == 0)
                    throw new EndOfStreamException("The image file became shorter.");
                got += n;
            }
            return want;
        }

        private static void Transfer(SafeFileHandle disk, long at, byte[] buf, int count, bool write)
        {
            if (!SetFilePointerEx(disk, at, 0, 0)
                || !(write ? WriteFile(disk, buf, count, out int n, 0) : ReadFile(disk, buf, count, out n, 0)))
                throw new Win32Exception();
            if (n != count)
                throw new IOException($"The disk {(write ? "took" : "gave")} {n} of {count} bytes at {at >> 20} MB.");
        }

        #endregion

        #region - Windows -

        private const int BusTypeUsb = 7;
        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
        private const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x700A0;
        private const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x70140;
        private const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x560000;
        private const uint FSCTL_LOCK_VOLUME = 0x90018;
        private const uint FSCTL_DISMOUNT_VOLUME = 0x90020;

        private static bool Control(SafeFileHandle h, uint code, byte[]? input, byte[]? output) =>
            DeviceIoControl(h, code, input, input?.Length ?? 0, output, output?.Length ?? 0, out _, 0);

        [DllImport("kernel32", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? input, int inputSize, [Out] byte[]? output, int outputSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool SetFilePointerEx(SafeFileHandle h, long distance, IntPtr newPosition, int method);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle h, byte[] buf, int count, out int written, IntPtr overlapped);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle h, [Out] byte[] buf, int count, out int read, IntPtr overlapped);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle h);

        [DllImport("kernel32", EntryPoint = "FindFirstVolumeW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstVolume([Out] char[] name, int length);

        [DllImport("kernel32", EntryPoint = "FindNextVolumeW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool FindNextVolume(IntPtr find, [Out] char[] name, int length);

        [DllImport("kernel32")]
        private static extern bool FindVolumeClose(IntPtr find);

        [DllImport("kernel32", EntryPoint = "GetVolumePathNamesForVolumeNameW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumePathNamesForVolumeName(string volume, [Out] char[] paths, int length, out int returned);

        #endregion
    }
}
