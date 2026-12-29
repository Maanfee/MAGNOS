// System.Collections.Generic: Queue<T>, Stack<T>, LinkedList<T> and
// PriorityQueue<TElement, TPriority> (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.Collections.Generic;

// inside the namespace: they go before M12.CoreLib's own List, KeyValuePair
using System.Collections;
using System.Collections.Generic;
using M12.CoreLib.Bcl.Collections.ObjectModel;

/// <summary>First in, first out, in a circular array.</summary>
public class Queue<T> : IEnumerable<T>, ICollection, IReadOnlyCollection<T>
{
    private T[] items;
    private int head;
    private int size;
    private int version;

    public Queue()
    {
        items = new T[0];
    }

    public Queue(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity", "Non-negative number required.");
        items = new T[capacity];
    }

    public Queue(IEnumerable<T> collection)
    {
        if (collection == null)
            throw new ArgumentNullException("collection");
        List<T> l = new List<T>(collection);
        items = l.ToArray();
        size = items.Length;
    }

    public int Count { get { return size; } }
    public int Capacity { get { return items.Length; } }

    private int At(int i)
    {
        int k = head + i;
        return k >= items.Length ? k - items.Length : k;
    }

    private void Resize(int capacity)
    {
        T[] n = new T[capacity];
        CopyTo(n, 0);
        items = n;
        head = 0;
        version++;
    }

    public void Enqueue(T item)
    {
        if (size == items.Length)
            Resize(items.Length < 2 ? 4 : items.Length * 2);
        items[At(size)] = item;
        size++;
        version++;
    }

    private static InvalidOperationException Empty() { return new InvalidOperationException("Queue empty."); }

    public T Dequeue()
    {
        if (size == 0)
            throw Empty();
        TryDequeue(out T r);
        return r;
    }

    public bool TryDequeue(out T result)
    {
        if (size == 0)
        {
            result = default!;
            return false;
        }
        result = items[head];
        items[head] = default!;
        head = At(1);
        size--;
        version++;
        return true;
    }

    public T Peek()
    {
        if (size == 0)
            throw Empty();
        return items[head];
    }

    public bool TryPeek(out T result)
    {
        result = size == 0 ? default! : items[head];
        return size != 0;
    }

    public bool Contains(T item)
    {
        for (int i = 0; i < size; i++)
            if (ByType.Equal<T>(items[At(i)], item))
                return true;
        return false;
    }

    public void Clear()
    {
        CorlibArray.Clear(items);
        head = 0;
        size = 0;
        version++;
    }

    public T[] ToArray()
    {
        T[] a = new T[size];
        CopyTo(a, 0);
        return a;
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        ListOps.CheckCopy(array, arrayIndex, size);
        for (int i = 0; i < size; i++)
            array[arrayIndex + i] = items[At(i)];
    }

    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity", "Non-negative number required.");
        if (items.Length < capacity)
            Resize(Max(items.Length * 2, items.Length + 4, capacity));
        return items.Length;
    }

    internal static int Max(int a, int b, int c)
    {
        int m = a > b ? a : b;
        return m > c ? m : c;
    }

    public void TrimExcess()
    {
        if (size < (int)(items.Length * 0.9))
            Resize(size);
    }

    void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<T>(this, array, index); }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }

    public Enumerator GetEnumerator() { return new Enumerator(this); }
    IEnumerator<T> IEnumerable<T>.GetEnumerator() { return new Enumerator(this); }
    IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this); }

    public struct Enumerator : IEnumerator<T>
    {
        private readonly Queue<T> q;
        private readonly int version;
        private int index;          // -1: not started, -2: ended

        internal Enumerator(Queue<T> q)
        {
            this.q = q;
            version = q.version;
            index = -1;
        }

        public void Dispose() { index = -2; }

        public bool MoveNext()
        {
            if (version != q.version)
                throw Changed.During();
            if (index == -2)
                return false;
            index++;
            if (index < q.size)
                return true;
            index = -2;
            return false;
        }

        public T Current
        {
            get
            {
                if (index == -1)
                    throw new InvalidOperationException("Enumeration has not started. Call MoveNext.");
                if (index == -2)
                    throw new InvalidOperationException("Enumeration already finished.");
                return q.items[q.At(index)];
            }
        }

        object? IEnumerator.Current { get { return Current; } }

        void IEnumerator.Reset()
        {
            if (version != q.version)
                throw Changed.During();
            index = -1;
        }
    }
}

/// <summary>Last in, first out; enumerated from the top.</summary>
public class Stack<T> : IEnumerable<T>, ICollection, IReadOnlyCollection<T>
{
    private T[] items;
    private int size;
    private int version;

    public Stack()
    {
        items = new T[0];
    }

    public Stack(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity", "Non-negative number required.");
        items = new T[capacity];
    }

    public Stack(IEnumerable<T> collection)
    {
        if (collection == null)
            throw new ArgumentNullException("collection");
        List<T> l = new List<T>(collection);
        items = l.ToArray();
        size = items.Length;
    }

    public int Count { get { return size; } }
    public int Capacity { get { return items.Length; } }

    private static InvalidOperationException Empty() { return new InvalidOperationException("Stack empty."); }

    public void Push(T item)
    {
        if (size == items.Length)
            CorlibArray.Resize<T>(ref items!, items.Length == 0 ? 4 : items.Length * 2);
        items[size] = item;
        size++;
        version++;
    }

    public T Pop()
    {
        if (size == 0)
            throw Empty();
        TryPop(out T r);
        return r;
    }

    public bool TryPop(out T result)
    {
        if (size == 0)
        {
            result = default!;
            return false;
        }
        size--;
        version++;
        result = items[size];
        items[size] = default!;
        return true;
    }

    public T Peek()
    {
        if (size == 0)
            throw Empty();
        return items[size - 1];
    }

    public bool TryPeek(out T result)
    {
        result = size == 0 ? default! : items[size - 1];
        return size != 0;
    }

    public bool Contains(T item) { return Search.Last<T>(items, item, size - 1, size) >= 0; }

    public void Clear()
    {
        CorlibArray.Clear(items, 0, size);
        size = 0;
        version++;
    }

    public T[] ToArray()
    {
        T[] a = new T[size];
        CopyTo(a, 0);
        return a;
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        ListOps.CheckCopy(array, arrayIndex, size);
        for (int i = 0; i < size; i++)
            array[arrayIndex + i] = items[size - 1 - i];
    }

    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity", "Non-negative number required.");
        if (items.Length < capacity)
        {
            CorlibArray.Resize<T>(ref items!, Queue<T>.Max(items.Length == 0 ? 4 : items.Length * 2, capacity, 0));
            version++;
        }
        return items.Length;
    }

    public void TrimExcess()
    {
        if (size < (int)(items.Length * 0.9))
            CorlibArray.Resize<T>(ref items!, size);
    }

    void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<T>(this, array, index); }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }

    public Enumerator GetEnumerator() { return new Enumerator(this); }
    IEnumerator<T> IEnumerable<T>.GetEnumerator() { return new Enumerator(this); }
    IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this); }

    public struct Enumerator : IEnumerator<T>
    {
        private readonly Stack<T> s;
        private readonly int version;
        private int index;          // -2: not started, -1: ended

        internal Enumerator(Stack<T> s)
        {
            this.s = s;
            version = s.version;
            index = -2;
        }

        public void Dispose() { index = -1; }

        public bool MoveNext()
        {
            if (version != s.version)
                throw Changed.During();
            if (index == -2)
                index = s.size;
            if (index == -1)
                return false;
            index--;
            return index >= 0;
        }

        public T Current
        {
            get
            {
                if (index == -2)
                    throw new InvalidOperationException("Enumeration has not started. Call MoveNext.");
                if (index == -1)
                    throw new InvalidOperationException("Enumeration already finished.");
                return s.items[index];
            }
        }

        object? IEnumerator.Current { get { return Current; } }

        void IEnumerator.Reset()
        {
            if (version != s.version)
                throw Changed.During();
            index = -2;
        }
    }
}

public sealed class LinkedListNode<T>
{
    internal LinkedList<T>? list;
    internal LinkedListNode<T>? next;
    internal LinkedListNode<T>? prev;
    internal T item;

    public LinkedListNode(T value)
    {
        item = value;
    }

    public LinkedList<T>? List { get { return list; } }
    public LinkedListNode<T>? Next { get { return next == null || next == list!.head ? null : next; } }
    public LinkedListNode<T>? Previous { get { return prev == null || this == list!.head ? null : prev; } }

    public T Value
    {
        get { return item; }
        set { item = value; }
    }
}

/// <summary>A ring of nodes: head.prev is the last one.</summary>
public class LinkedList<T> : ICollection<T>, ICollection, IReadOnlyCollection<T>
{
    internal LinkedListNode<T>? head;
    private int count;
    private int version;

    public LinkedList()
    {
    }

    public LinkedList(IEnumerable<T> collection)
    {
        if (collection == null)
            throw new ArgumentNullException("collection");
        foreach (T v in collection)
            AddLast(v);
    }

    public int Count { get { return count; } }
    public LinkedListNode<T>? First { get { return head; } }
    public LinkedListNode<T>? Last { get { return head == null ? null : head.prev; } }
    bool ICollection<T>.IsReadOnly { get { return false; } }
    void ICollection<T>.Add(T value) { AddLast(value); }

    private void Mine(LinkedListNode<T> node)
    {
        if (node == null)
            throw new ArgumentNullException("node");
        if (node.list != this)
            throw new InvalidOperationException("The LinkedList node does not belong to current LinkedList.");
    }

    private static void Free(LinkedListNode<T> node)
    {
        if (node == null)
            throw new ArgumentNullException("node");
        if (node.list != null)
            throw new InvalidOperationException("The LinkedList node already belongs to a LinkedList.");
    }

    // before `at`; null: the first node of an empty list
    private void Link(LinkedListNode<T>? at, LinkedListNode<T> n)
    {
        n.list = this;
        if (at == null)
        {
            n.next = n;
            n.prev = n;
            head = n;
        }
        else
        {
            n.next = at;
            n.prev = at.prev;
            at.prev!.next = n;
            at.prev = n;
        }
        version++;
        count++;
    }

    public LinkedListNode<T> AddAfter(LinkedListNode<T> node, T value)
    {
        Mine(node);
        LinkedListNode<T> n = new LinkedListNode<T>(value);
        Link(node.next, n);
        return n;
    }

    public void AddAfter(LinkedListNode<T> node, LinkedListNode<T> newNode)
    {
        Mine(node);
        Free(newNode);
        Link(node.next, newNode);
    }

    public LinkedListNode<T> AddBefore(LinkedListNode<T> node, T value)
    {
        Mine(node);
        LinkedListNode<T> n = new LinkedListNode<T>(value);
        Link(node, n);
        if (node == head)
            head = n;
        return n;
    }

    public void AddBefore(LinkedListNode<T> node, LinkedListNode<T> newNode)
    {
        Mine(node);
        Free(newNode);
        Link(node, newNode);
        if (node == head)
            head = newNode;
    }

    public LinkedListNode<T> AddFirst(T value)
    {
        LinkedListNode<T> n = new LinkedListNode<T>(value);
        Link(head, n);
        head = n;
        return n;
    }

    public void AddFirst(LinkedListNode<T> node)
    {
        Free(node);
        Link(head, node);
        head = node;
    }

    public LinkedListNode<T> AddLast(T value)
    {
        LinkedListNode<T> n = new LinkedListNode<T>(value);
        Link(head, n);
        return n;
    }

    public void AddLast(LinkedListNode<T> node)
    {
        Free(node);
        Link(head, node);
    }

    private void Unlink(LinkedListNode<T> n)
    {
        if (n.next == n)
            head = null;
        else
        {
            n.next!.prev = n.prev;
            n.prev!.next = n.next;
            if (head == n)
                head = n.next;
        }
        n.list = null;
        n.next = null;
        n.prev = null;
        count--;
        version++;
    }

    public void Remove(LinkedListNode<T> node)
    {
        Mine(node);
        Unlink(node);
    }

    public bool Remove(T value)
    {
        LinkedListNode<T>? n = Find(value);
        if (n == null)
            return false;
        Unlink(n);
        return true;
    }

    public void RemoveFirst()
    {
        if (head == null)
            throw new InvalidOperationException("The LinkedList is empty.");
        Unlink(head);
    }

    public void RemoveLast()
    {
        if (head == null)
            throw new InvalidOperationException("The LinkedList is empty.");
        Unlink(head.prev!);
    }

    public void Clear()
    {
        LinkedListNode<T>? n = head;
        while (n != null)
        {
            LinkedListNode<T>? next = n.Next;
            n.list = null;
            n.next = null;
            n.prev = null;
            n = next;
        }
        head = null;
        count = 0;
        version++;
    }

    public LinkedListNode<T>? Find(T value)
    {
        for (LinkedListNode<T>? n = head; n != null; n = n.Next)
            if (ByType.Equal<T>(n.item, value))
                return n;
        return null;
    }

    public LinkedListNode<T>? FindLast(T value)
    {
        for (LinkedListNode<T>? n = Last; n != null; n = n.Previous)
            if (ByType.Equal<T>(n.item, value))
                return n;
        return null;
    }

    public bool Contains(T value) { return Find(value) != null; }

    public void CopyTo(T[] array, int index)
    {
        ListOps.CheckCopy(array, index, count);
        for (LinkedListNode<T>? n = head; n != null; n = n.Next)
            array[index++] = n.item;
    }

    void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<T>(this, array, index); }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }

    public Enumerator GetEnumerator() { return new Enumerator(this); }
    IEnumerator<T> IEnumerable<T>.GetEnumerator() { return new Enumerator(this); }
    IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this); }

    public struct Enumerator : IEnumerator<T>
    {
        private readonly LinkedList<T> list;
        private readonly int version;
        private LinkedListNode<T>? node;
        private T current;
        private int index;

        internal Enumerator(LinkedList<T> list)
        {
            this.list = list;
            version = list.version;
            node = list.head;
            current = default!;
            index = 0;
        }

        public T Current { get { return current; } }

        object? IEnumerator.Current
        {
            get
            {
                if (index == 0 || index == list.count + 1)
                    throw Changed.Outside();
                return current;
            }
        }

        public bool MoveNext()
        {
            if (version != list.version)
                throw Changed.During();
            if (node == null)
            {
                index = list.count + 1;
                return false;
            }
            index++;
            current = node.item;
            node = node.Next;
            return true;
        }

        void IEnumerator.Reset()
        {
            if (version != list.version)
                throw Changed.During();
            current = default!;
            node = list.head;
            index = 0;
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>The element of least priority first: a heap with four children a
/// node, as .NET's (equal priorities leave in the same order as there).</summary>
public class PriorityQueue<TElement, TPriority>
{
    private (TElement Element, TPriority Priority)[] nodes;
    private int size;
    private int version;
    private readonly IComparer<TPriority>? comparer;

    public PriorityQueue() : this(0, null) { }
    public PriorityQueue(int initialCapacity) : this(initialCapacity, null) { }
    public PriorityQueue(IComparer<TPriority>? comparer) : this(0, comparer) { }

    public PriorityQueue(int initialCapacity, IComparer<TPriority>? comparer)
    {
        if (initialCapacity < 0)
            throw new ArgumentOutOfRangeException("initialCapacity");
        nodes = new (TElement, TPriority)[initialCapacity];
        this.comparer = comparer == Comparer<TPriority>.Default ? null : comparer;
    }

    public PriorityQueue(IEnumerable<(TElement Element, TPriority Priority)> items) : this(items, null) { }

    public PriorityQueue(IEnumerable<(TElement Element, TPriority Priority)> items, IComparer<TPriority>? comparer) : this(0, comparer)
    {
        if (items == null)
            throw new ArgumentNullException("items");
        nodes = new List<(TElement, TPriority)>(items).ToArray();
        size = nodes.Length;
        Heapify();
    }

    public int Count { get { return size; } }
    public int Capacity { get { return nodes.Length; } }
    public IComparer<TPriority> Comparer { get { return comparer ?? Comparer<TPriority>.Default; } }
    public UnorderedItemsCollection UnorderedItems { get { return new UnorderedItemsCollection(this); } }

    private int Compare(TPriority a, TPriority b)
    {
        return comparer == null ? ByType.Compare<TPriority>(a, b) : comparer.Compare(a, b);
    }

    private void Grow(int min)
    {
        CorlibArray.Resize<(TElement Element, TPriority Priority)>(ref nodes!, Queue<int>.Max(nodes.Length * 2, nodes.Length + 4, min));
    }

    private void Heapify()
    {
        if (size > 1)
            for (int i = (size - 2) >> 2; i >= 0; i--)
                Down(nodes[i], i);
    }

    private void Up((TElement Element, TPriority Priority) node, int i)
    {
        while (i > 0)
        {
            int parent = (i - 1) >> 2;
            if (Compare(node.Priority, nodes[parent].Priority) >= 0)
                break;
            nodes[i] = nodes[parent];
            i = parent;
        }
        nodes[i] = node;
    }

    private void Down((TElement Element, TPriority Priority) node, int i)
    {
        while (true)
        {
            int child = (i << 2) + 1;
            if (child >= size)
                break;
            int least = child;
            int end = child + 4 < size ? child + 4 : size;
            for (int k = child + 1; k < end; k++)
                if (Compare(nodes[k].Priority, nodes[least].Priority) < 0)
                    least = k;
            if (Compare(node.Priority, nodes[least].Priority) <= 0)
                break;
            nodes[i] = nodes[least];
            i = least;
        }
        nodes[i] = node;
    }

    private void RemoveRoot()
    {
        size--;
        version++;
        (TElement, TPriority) last = nodes[size];
        nodes[size] = default;
        if (size > 0)
            Down(last, 0);
    }

    public void Enqueue(TElement element, TPriority priority)
    {
        if (size == nodes.Length)
            Grow(size + 1);
        int at = size;
        size++;
        version++;
        Up((element, priority), at);
    }

    private static InvalidOperationException Empty() { return new InvalidOperationException("Queue empty."); }

    public TElement Peek()
    {
        if (size == 0)
            throw Empty();
        return nodes[0].Element;
    }

    public TElement Dequeue()
    {
        if (size == 0)
            throw Empty();
        TElement e = nodes[0].Element;
        RemoveRoot();
        return e;
    }

    public TElement DequeueEnqueue(TElement element, TPriority priority)
    {
        if (size == 0)
            throw Empty();
        TElement e = nodes[0].Element;
        Down((element, priority), 0);
        version++;
        return e;
    }

    public TElement EnqueueDequeue(TElement element, TPriority priority)
    {
        if (size == 0 || Compare(priority, nodes[0].Priority) <= 0)
            return element;
        return DequeueEnqueue(element, priority);
    }

    public bool TryPeek(out TElement element, out TPriority priority)
    {
        element = size == 0 ? default! : nodes[0].Element;
        priority = size == 0 ? default! : nodes[0].Priority;
        return size != 0;
    }

    public bool TryDequeue(out TElement element, out TPriority priority)
    {
        if (!TryPeek(out element, out priority))
            return false;
        RemoveRoot();
        return true;
    }

    public void EnqueueRange(IEnumerable<(TElement Element, TPriority Priority)> items)
    {
        if (items == null)
            throw new ArgumentNullException("items");
        bool heap = size == 0;
        foreach ((TElement Element, TPriority Priority) n in items)
        {
            if (!heap)
            {
                Enqueue(n.Element, n.Priority);
                continue;
            }
            if (size == nodes.Length)
                Grow(size + 1);
            nodes[size] = n;
            size++;
        }
        version++;
        if (heap)
            Heapify();
    }

    public void EnqueueRange(IEnumerable<TElement> elements, TPriority priority)
    {
        if (elements == null)
            throw new ArgumentNullException("elements");
        foreach (TElement e in elements)
            Enqueue(e, priority);
    }

    public bool Remove(TElement element, out TElement removedElement, out TPriority priority, IEqualityComparer<TElement>? equalityComparer = null)
    {
        for (int i = 0; i < size; i++)
        {
            if (!(equalityComparer == null ? ByType.Equal<TElement>(nodes[i].Element, element) : equalityComparer.Equals(nodes[i].Element, element)))
                continue;
            removedElement = nodes[i].Element;
            priority = nodes[i].Priority;
            size--;
            (TElement Element, TPriority Priority) last = nodes[size];
            nodes[size] = default;
            if (i < size)
            {
                if (Compare(last.Priority, priority) < 0)
                    Up(last, i);
                else
                    Down(last, i);
            }
            version++;
            return true;
        }
        removedElement = default!;
        priority = default!;
        return false;
    }

    public void Clear()
    {
        CorlibArray.Clear(nodes, 0, size);
        size = 0;
        version++;
    }

    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity");
        if (nodes.Length < capacity)
        {
            Grow(capacity);
            version++;
        }
        return nodes.Length;
    }

    public void TrimExcess()
    {
        if (size < (int)(nodes.Length * 0.9))
        {
            CorlibArray.Resize<(TElement Element, TPriority Priority)>(ref nodes!, size);
            version++;
        }
    }

    public sealed class UnorderedItemsCollection : IReadOnlyCollection<(TElement Element, TPriority Priority)>
    {
        private readonly PriorityQueue<TElement, TPriority> q;

        internal UnorderedItemsCollection(PriorityQueue<TElement, TPriority> q) { this.q = q; }

        public int Count { get { return q.size; } }

        public IEnumerator<(TElement Element, TPriority Priority)> GetEnumerator()
        {
            int v = q.version;
            for (int i = 0; i < q.size; i++)
            {
                yield return q.nodes[i];
                if (v != q.version)
                    throw Changed.During();
            }
        }

        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }
}
