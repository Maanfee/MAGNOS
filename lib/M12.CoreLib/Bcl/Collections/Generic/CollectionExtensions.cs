// System.Collections.Generic.CollectionExtensions (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.Collections.Generic;

using System.Collections.Generic;
using M12.CoreLib.Bcl.Collections.ObjectModel;

public static class CorlibCollectionExtensions
{
    public static TValue? GetValueOrDefault<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary, TKey key)
    {
        return GetValueOrDefault<TKey, TValue>(dictionary, key, default!);
    }

    public static TValue GetValueOrDefault<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary, TKey key, TValue defaultValue)
    {
        if (dictionary == null)
            throw new ArgumentNullException("dictionary");
        return dictionary.TryGetValue(key, out TValue? v) ? v : defaultValue;
    }

    public static bool TryAdd<TKey, TValue>(IDictionary<TKey, TValue> dictionary, TKey key, TValue value)
    {
        if (dictionary == null)
            throw new ArgumentNullException("dictionary");
        if (dictionary.ContainsKey(key))
            return false;
        dictionary.Add(key, value);
        return true;
    }

    public static bool Remove<TKey, TValue>(IDictionary<TKey, TValue> dictionary, TKey key, out TValue value)
    {
        if (dictionary == null)
            throw new ArgumentNullException("dictionary");
        if (!dictionary.TryGetValue(key, out value!))
            return false;
        dictionary.Remove(key);
        return true;
    }

    public static ReadOnlyCollection<T> AsReadOnly<T>(IList<T> list) { return new ReadOnlyCollection<T>(list); }
}
