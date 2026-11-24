using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace BlackSoulsTrainer;

// Ruby 1.9 object layouts and root offsets for the game's shipped 32-bit RGSS300.dll.
internal sealed class RgssRuntime(IGameMemory memory, long moduleBase)
{
    private const int SymbolsRva = 0x25A2AC;
    private const int GlobalsRva = 0x2AC044;
    private const int ObjectClassRva = 0x2AC098;
    private const int GlobalGetterRva = 0x25FF0;
    private const int Embedded = 0x2000;
    private const int ArrayShared = 0x4000;
    internal const int False = 0, True = 2;
    internal const int Nil = 4;
    private readonly Dictionary<string, int> _symbols = new(StringComparer.Ordinal);
    private readonly Dictionary<int, long> _globalValues = new();
    private (int Symbols, int Globals, int Object)? _roots;
    internal int Generation { get; private set; }

    internal bool RefreshRoots()
    {
        if (Word(moduleBase + SymbolsRva) is not int symbols || !Pointer(symbols) ||
            Word(moduleBase + GlobalsRva) is not int globals || !Pointer(globals) ||
            Word(moduleBase + ObjectClassRva) is not int root || Type(root) != 2)
            return false;

        var roots = (symbols, globals, root);
        if (_roots != roots)
        {
            _roots = roots;
            _symbols.Clear();
            _globalValues.Clear();
            Generation++;
        }
        return true;
    }

    internal static long FindModuleBase(ProcessModule module)
    {
        if (!module.ModuleName.Equals("RGSS300.dll", StringComparison.OrdinalIgnoreCase))
            return 0;
        return IsSupportedLibrary(module.FileName) ? module.BaseAddress.ToInt64() : 0;
    }

    internal static bool IsSupportedLibrary(string path)
    {
        if (!File.Exists(path)) return false;
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)) ==
            "B9BE93AFB4D6BE8059F1DB7B04A7DEA275CE865C517974C2F3D942F108D941BD";
    }

    internal static bool Pointer(long value) => value is >= 0x10000 and <= 0x7FFFFFFC && (value & 3) == 0;
    internal int? Word(long address) => Pointer(address) ? memory.ReadRawInt32(address) : null;
    internal static int? Fixnum(int? value) => value is int raw && (raw & 1) == 1 ? raw >> 1 : null;
    internal int? Type(long address) => Word(address) & 0x1F;

    internal bool TryReplaceFixnum(long address, int expected, int value)
        => Fixnum(Word(address)) == expected && memory.WriteRawInt32(address, GameMemory.EncodeFixnum(value));

    internal bool TryReplaceWord(long address, int expected, int value)
        => Word(address) == expected && (expected == value || memory.WriteRawInt32(address, value));

    internal int? Symbol(string name)
    {
        if (_symbols.TryGetValue(name, out int id)) return id;
        foreach (var entry in Entries(Word(moduleBase + SymbolsRva)))
        {
            string? text = String(entry.Key);
            if (text is not null) _symbols[text] = entry.Value;
        }
        return _symbols.TryGetValue(name, out id) ? id : null;
    }

    internal int? Global(string name)
    {
        if (Symbol(name) is not int id) return null;
        if (!_globalValues.TryGetValue(id, out long address))
        {
            int? entry = Get(Word(moduleBase + GlobalsRva), id);
            if (entry is not int e || !Pointer(e) || Word(e) is not int variable ||
                !Pointer(variable) || Word(variable + 8L) != moduleBase + GlobalGetterRva)
                return null;
            _globalValues[id] = address = variable + 4L;
        }
        return Word(address);
    }

    internal int? Constant(string name, int? scope = null)
    {
        int? owner = scope ?? Word(moduleBase + ObjectClassRva);
        if (owner is not int cls || Type(cls) is not (2 or 3) || Symbol(name) is not int id ||
            Word(cls + 8L) is not int extension || !Pointer(extension))
            return null;
        return Get(Word(extension + 4L), id);
    }

    internal int? ModuleVariable(int module, string name)
    {
        if (Type(module) != 3 || Symbol(name) is not int id || Word(module + 8L) is not int extension ||
            !Pointer(extension))
            return null;
        return Get(Word(extension + 4L), id);
    }

    internal long? FieldAddress(int obj, string field)
    {
        if (Symbol(field) is not int id || !memory.TryRead(obj, 20, out var data))
            return null;
        int flags = BitConverter.ToInt32(data);
        if ((flags & 0x1F) != 1) return null;
        if ((flags & Embedded) != 0)
        {
            int klass = BitConverter.ToInt32(data, 4);
            return Pointer(klass) && Get(Word(klass + 16L), id) is >= 0 and < 3 and int index
                ? obj + 8L + index * 4L : null;
        }

        int count = BitConverter.ToInt32(data, 8);
        int values = BitConverter.ToInt32(data, 12);
        int table = BitConverter.ToInt32(data, 16);
        return count is > 0 and <= 4096 && Pointer(values) &&
            Get(table, id) is >= 0 and int offset && offset < count
            ? values + offset * 4L : null;
    }

    internal int? Field(int obj, string name) => FieldAddress(obj, name) is long address ? Word(address) : null;
    internal int? IntegerField(int obj, string name) => Fixnum(Field(obj, name));

    internal int? ArrayItem(int? array, int index, int? missing = null)
    {
        if (ArrayStorage(array) is not { } storage) return null;
        return index >= 0 && index < storage.Count ? Word(storage.Values + 4L * index) : missing;
    }

    internal long? WritableArrayItemAddress(int? array, int index)
        => ArrayStorage(array) is { Shared: false } storage && index >= 0 && index < storage.Count
            ? storage.Values + 4L * index : null;

    internal int[]? Array(int? array)
    {
        if (ArrayStorage(array) is not { } storage) return null;
        if (storage.Count == 0) return [];
        if (!memory.TryRead(storage.Values, storage.Count * 4, out var buffer)) return null;
        int[] result = new int[storage.Count];
        Buffer.BlockCopy(buffer, 0, result, 0, buffer.Length);
        return result;
    }

    internal int[]? Integers(int? array, int? size = null)
    {
        var raw = Array(array);
        if (raw is null || (size is int n && raw.Length != n) || raw.Any(value => (value & 1) == 0))
            return null;
        return System.Array.ConvertAll(raw, value => value >> 1);
    }

    private (long Values, int Count, bool Shared)? ArrayStorage(int? array)
    {
        if (array is not int a || !Pointer(a) || !memory.TryRead(a, 20, out var data)) return null;
        int flags = BitConverter.ToInt32(data);
        if ((flags & 0x1F) != 7) return null;
        if ((flags & Embedded) != 0) return (a + 8L, (flags >> 15) & 3, false);
        int count = BitConverter.ToInt32(data, 8);
        int values = BitConverter.ToInt32(data, 16);
        return count == 0 || (count is > 0 and <= 16384 && Pointer(values))
            ? (values, count, (flags & ArrayShared) != 0) : null;
    }

    internal int? HashValue(int? hash, int key)
        => hash is int value && Type(value) == 8 ? Get(Word(value + 8L), key) : null;

    internal IEnumerable<(int Key, int Value, long ValueAddress)> HashEntries(int? hash)
        => hash is int value && Type(value) == 8 ? Entries(Word(value + 8L)) : [];

    internal double? Number(int? raw)
    {
        if (Fixnum(raw) is int integer) return integer;
        if (raw is not int value || Type(value) != 4 || !memory.TryRead(value + 8L, 8, out var data))
            return null;
        double result = BitConverter.ToDouble(data);
        return double.IsFinite(result) ? result : null;
    }

    internal string? String(int? raw)
    {
        if (raw is not int value || !Pointer(value) || !memory.TryRead(value, 20, out var data))
            return null;
        int flags = BitConverter.ToInt32(data);
        if ((flags & 0x1F) != 5) return null;
        if ((flags & Embedded) == 0)
        {
            int count = (flags >> 14) & 0x1F;
            return count <= 12 ? Encoding.UTF8.GetString(data, 8, count) : null;
        }
        int length = BitConverter.ToInt32(data, 8);
        int pointer = BitConverter.ToInt32(data, 12);
        if (length == 0) return "";
        return length is > 0 and <= 65536 && memory.TryRead(pointer, length, out var bytes)
            ? Encoding.UTF8.GetString(bytes) : null;
    }

    internal int[]? ClassParameters(int? table, int level)
    {
        // RPG::Class @params stores eight signed 16-bit values for each level.
        if (table is not int obj || Type(obj) != 12 || Word(obj + 16L) is not int native ||
            !Pointer(native) || !memory.TryRead(native + 8L, 24, out var descriptor))
            return null;
        int width = BitConverter.ToInt32(descriptor, 4);
        int levels = BitConverter.ToInt32(descriptor, 8);
        int depth = BitConverter.ToInt32(descriptor, 12);
        int size = BitConverter.ToInt32(descriptor, 16);
        int values = BitConverter.ToInt32(descriptor, 20);
        if (width != 8 || levels is < 2 or > 10000 || depth != 1 || size != width * levels ||
            !Pointer(values) || level < 0 || level >= levels ||
            !memory.TryRead(values + level * 16L, 16, out var data))
            return null;

        return Enumerable.Range(0, 8).Select(i => (int)BitConverter.ToInt16(data, i * 2)).ToArray();
    }

    private int? Get(int? table, int key)
    {
        foreach (var entry in Entries(table))
            if (entry.Key == key) return entry.Value;
        return null;
    }

    private IEnumerable<(int Key, int Value, long ValueAddress)> Entries(int? table)
    {
        if (table is not int start || !Pointer(start) || !memory.TryRead(start, 24, out var header))
            yield break;
        int flags = BitConverter.ToInt32(header, 8);
        int count = flags >> 1;
        if (count is <= 0 or > 65536) yield break;

        if ((flags & 1) != 0)
        {
            int bins = BitConverter.ToInt32(header, 12);
            if (count > 5 || !Pointer(bins) || !memory.TryRead(bins, count * 8, out var pairs))
                yield break;
            for (int i = 0; i < count; i++)
                yield return (BitConverter.ToInt32(pairs, i * 8), BitConverter.ToInt32(pairs, i * 8 + 4), bins + i * 8L + 4);
            yield break;
        }

        int entry = BitConverter.ToInt32(header, 16);
        for (int i = 0; i < count && Pointer(entry); i++)
        {
            if (!memory.TryRead(entry, 24, out var row)) yield break;
            yield return (BitConverter.ToInt32(row, 4), BitConverter.ToInt32(row, 8), entry + 8L);
            entry = BitConverter.ToInt32(row, 16);
        }
    }
}
