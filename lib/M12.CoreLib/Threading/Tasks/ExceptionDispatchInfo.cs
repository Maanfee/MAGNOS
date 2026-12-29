// System.Runtime.ExceptionServices.ExceptionDispatchInfo for programs on
// Magnos: the code of an `await` in a finally block throws the caught
// exception again through it (docs/Threads.md). There is no stack trace to
// keep, so it is the exception and a throw.
namespace M12.CoreLib.Threading.ExceptionServices;

using System;

public sealed class ExceptionDispatchInfo
{
    private readonly Exception _e;

    private ExceptionDispatchInfo(Exception e)
    {
        _e = e;
    }

    public Exception SourceException
    {
        get { return _e; }
    }

    public static ExceptionDispatchInfo Capture(Exception source)
    {
        if (source == null)
            throw new ArgumentNullException("source");
        return new ExceptionDispatchInfo(source);
    }

    public void Throw()
    {
        throw _e;
    }

    public static void Throw(Exception source)
    {
        if (source == null)
            throw new ArgumentNullException("source");
        throw source;
    }
}
