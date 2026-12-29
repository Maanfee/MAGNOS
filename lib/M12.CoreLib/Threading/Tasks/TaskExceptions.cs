// The exceptions of tasks and cancellation for Magnos (C# roadmap 3.5,
// docs/Threads.md), and the few members of System.Environment programs with
// threads use.

using System;
using System.Collections.Generic;

namespace M12.CoreLib.Threading.Exceptions
{
    public class OperationCanceledException : SystemException
    {
        private readonly CancellationToken _token;

        public OperationCanceledException() : base("The operation was canceled.") { }

        public OperationCanceledException(string message) : base(message) { }

        public OperationCanceledException(string message, Exception innerException) : base(message, innerException) { }

        public OperationCanceledException(CancellationToken token) : base("The operation was canceled.")
        {
            _token = token;
        }

        public OperationCanceledException(string message, CancellationToken token) : base(message)
        {
            _token = token;
        }

        public CancellationToken CancellationToken
        {
            get { return _token; }
        }
    }

    /// <summary>Several exceptions as one: what Wait and Result of a failed
    /// task throw.</summary>
    public class AggregateException : Exception
    {
        private const string Default = "One or more errors occurred.";

        private readonly List<Exception> _inner;

        public AggregateException() : base(Default)
        {
            _inner = new List<Exception>();
        }

        public AggregateException(string message) : base(message)
        {
            _inner = new List<Exception>();
        }

        public AggregateException(string message, Exception innerException) : this(message, One(innerException)) { }

        public AggregateException(params Exception[] innerExceptions) : this(Default, Copy(innerExceptions)) { }

        public AggregateException(string message, params Exception[] innerExceptions) : this(message, Copy(innerExceptions)) { }

        public AggregateException(IEnumerable<Exception> innerExceptions) : this(Default, Copy(innerExceptions)) { }

        public AggregateException(string message, IEnumerable<Exception> innerExceptions) : this(message, Copy(innerExceptions)) { }

        private AggregateException(string message, List<Exception> inner) : base(Text(message, inner), inner.Count == 0 ? null : inner[0])
        {
            _inner = inner;
        }

        private static List<Exception> One(Exception e)
        {
            if (e == null)
                throw new ArgumentNullException("innerException");
            List<Exception> l = new List<Exception>();
            l.Add(e);
            return l;
        }

        private static List<Exception> Copy(Exception[] from)
        {
            if (from == null)
                throw new ArgumentNullException("innerExceptions");
            List<Exception> l = new List<Exception>();
            for (int i = 0; i < from.Length; i++)
                l.Add(Checked(from[i]));
            return l;
        }

        private static List<Exception> Copy(IEnumerable<Exception> from)
        {
            if (from == null)
                throw new ArgumentNullException("innerExceptions");
            List<Exception> l = new List<Exception>();
            foreach (Exception e in from)
                l.Add(Checked(e));
            return l;
        }

        private static Exception Checked(Exception e)
        {
            if (e == null)
                throw new ArgumentException("An element of innerExceptions was null.");
            return e;
        }

        // .NET's Message: the text, then each inner one's in parentheses
        private static string Text(string message, List<Exception> inner)
        {
            string s = message;
            for (int i = 0; i < inner.Count; i++)
                s = s + " (" + inner[i].Message + ")";
            return s;
        }

        public System.Collections.ObjectModel.ReadOnlyCollection<Exception> InnerExceptions
        {
            get { return new System.Collections.ObjectModel.ReadOnlyCollection<Exception>(_inner); }
        }

        internal List<Exception> Inner
        {
            get { return _inner; }
        }

        public AggregateException Flatten()
        {
            List<Exception> flat = new List<Exception>();
            AddFlat(flat, this);
            return new AggregateException(Default, flat);
        }

        private static void AddFlat(List<Exception> to, AggregateException a)
        {
            for (int i = 0; i < a._inner.Count; i++)
            {
                AggregateException nested = a._inner[i] as AggregateException;
                if (nested != null)
                    AddFlat(to, nested);
                else
                    to.Add(a._inner[i]);
            }
        }

        /// <summary>The ones predicate refuses come out as a new one.</summary>
        public void Handle(Func<Exception, bool> predicate)
        {
            if (predicate == null)
                throw new ArgumentNullException("predicate");
            List<Exception> left = null;
            for (int i = 0; i < _inner.Count; i++)
                if (!predicate(_inner[i]))
                {
                    if (left == null)
                        left = new List<Exception>();
                    left.Add(_inner[i]);
                }
            if (left != null)
                throw new AggregateException(Default, left);
        }
    }

    public static class CorlibEnvironment
    {
        private static int s_processors;

        public static int ProcessorCount
        {
            get
            {
                if (s_processors == 0)
                    s_processors = ThreadRuntime.Control(M12.Abi.ThreadABI.TC_CPUS, 0);
                return s_processors;
            }
        }

        public static int CurrentManagedThreadId
        {
            get { return MonitorLock.Me(); }
        }

        public static int TickCount
        {
            get { return ThreadRuntime.Ticks(); }
        }
    }
}

namespace M12.CoreLib.Threading.Tasks
{
    using M12.CoreLib.Threading.Exceptions;

    public class TaskCanceledException : OperationCanceledException
    {
        private readonly Task _task;

        public TaskCanceledException() : base("A task was canceled.") { }

        public TaskCanceledException(string message) : base(message) { }

        public TaskCanceledException(string message, Exception innerException) : base(message, innerException) { }

        public TaskCanceledException(Task task) : base("A task was canceled.", task == null ? default(CancellationToken) : task.Token)
        {
            _task = task;
        }

        internal TaskCanceledException(string message, CancellationToken token) : base(message, token) { }

        public Task Task
        {
            get { return _task; }
        }
    }
}
