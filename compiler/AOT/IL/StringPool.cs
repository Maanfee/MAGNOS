namespace M12.AOT.IL;

public class StringPool
{
    private readonly Dictionary<string, int> _stringToOffset = new();
    private readonly List<string> _strings = new();
    private int _offset = 0;

    public void AddString(string value)
    {
        if (!_stringToOffset.ContainsKey(value))
        {
            _stringToOffset[value] = _offset;
            _strings.Add(value);
            // Compute offset for the next string: length (4 bytes) + data + null terminator
            _offset += 4 + value.Length + 1;
        }
    }

    public int GetOffset(string value)
    {
        if (_stringToOffset.TryGetValue(value, out var offset))
            return offset;
        throw new KeyNotFoundException($"String '{value}' not in pool");
    }

    public List<string> GetAllStrings() => new(_strings);
    public int TotalSize => _offset;
}