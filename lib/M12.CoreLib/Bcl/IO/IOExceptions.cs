// System.IO's exceptions, and an errno as one of them (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.IO
{
    using Abi = M12.Abi.SyscallABI;

    public class IOException : SystemException
    {
        public IOException() : base("I/O error occurred.") { }
        public IOException(string? message) : base(message) { }
        public IOException(string? message, Exception? innerException) : base(message, innerException) { }
    }

    public class FileNotFoundException : System.IO.IOException
    {
        public string? FileName { get; }
        public FileNotFoundException() : base("Unable to find the specified file.") { }
        public FileNotFoundException(string? message) : base(message) { }
        public FileNotFoundException(string? message, Exception? innerException) : base(message, innerException) { }
        public FileNotFoundException(string? message, string? fileName) : base(message) { FileName = fileName; }
    }

    public class DirectoryNotFoundException : System.IO.IOException
    {
        public DirectoryNotFoundException() : base("Attempted to access a path that is not on the disk.") { }
        public DirectoryNotFoundException(string? message) : base(message) { }
        public DirectoryNotFoundException(string? message, Exception? innerException) : base(message, innerException) { }
    }

    public class EndOfStreamException : System.IO.IOException
    {
        public EndOfStreamException() : base("Attempted to read past the end of the stream.") { }
        public EndOfStreamException(string? message) : base(message) { }
        public EndOfStreamException(string? message, Exception? innerException) : base(message, innerException) { }
    }

    public class PathTooLongException : System.IO.IOException
    {
        public PathTooLongException() : base("The specified file name or path is too long, or a component of the specified path is too long.") { }
        public PathTooLongException(string? message) : base(message) { }
        public PathTooLongException(string? message, Exception? innerException) : base(message, innerException) { }
    }

    internal static class IOFail
    {
        /// <summary>What .NET on Linux throws for the errno; null path: a call on an open file.</summary>
        internal static Exception Of(int errno, string? path, bool directory = false)
        {
            string at = path == null ? "" : " : '" + path + "'";
            switch (errno)
            {
                case Abi.ENOENT:
                    return directory ? new System.IO.DirectoryNotFoundException("Could not find a part of the path '" + path + "'.")
                        : new System.IO.FileNotFoundException("Could not find file '" + path + "'.", path);
                case Abi.ENOTDIR:
                    return new System.IO.DirectoryNotFoundException("Could not find a part of the path '" + path + "'.");
                case Abi.EACCES: case Abi.EPERM: case Abi.EBADF:
                    return new System.UnauthorizedAccessException(path == null ? "Access to the path is denied." : "Access to the path '" + path + "' is denied.");
                case Abi.EISDIR:
                    return new System.UnauthorizedAccessException("Access to the path '" + path + "' is denied.");
                case Abi.ENAMETOOLONG:
                    return new System.IO.PathTooLongException("The path '" + path + "' is too long, or a component of the specified path is too long.");
                case Abi.EEXIST:
                    return new System.IO.IOException("The file '" + path + "' already exists.");
                case Abi.ENOTEMPTY: return new System.IO.IOException("Directory not empty" + at);
                case Abi.EROFS: return new System.IO.IOException("Read-only file system" + at);
                case Abi.ENOSPC: return new System.IO.IOException("No space left on device" + at);
                case Abi.EINVAL: return new System.IO.IOException("Invalid argument" + at);
                case Abi.EBUSY: return new System.IO.IOException("Device or resource busy" + at);
                case Abi.EMFILE: case Abi.ENFILE: return new System.IO.IOException("Too many open files" + at);
                case Abi.EFBIG: case Abi.EOVERFLOW: return new System.IO.IOException("File too large" + at);
                case Abi.EPIPE: return new System.IO.IOException("Broken pipe" + at);
                case Abi.EIO: return new System.IO.IOException("Input/output error" + at);
            }
            return new System.IO.IOException("Error " + errno + at);
        }
    }
}

namespace M12.CoreLib.Bcl
{
    public class UnauthorizedAccessException : SystemException
    {
        public UnauthorizedAccessException() : base("Attempted to perform an unauthorized operation.") { }
        public UnauthorizedAccessException(string? message) : base(message) { }
        public UnauthorizedAccessException(string? message, Exception? inner) : base(message, inner) { }
    }
}
