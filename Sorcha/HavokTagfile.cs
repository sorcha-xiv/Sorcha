using System.Buffers.Binary;
using System.Text;

namespace Sorcha;

// Reads the Havok binary tagfile inside a .pap or .sklb (Havok 2014.1's "hkt" format): the classes it declares, then its
// objects by those classes. Values stay plain (int, float, string, HavokObject for a struct, int for a reference to
// another object) and arrays are object?[]. Vectors and byte arrays are only where they sit in the file (HavokVectors,
// Range), so a caller can change them in a copy without writing the format, and long ones cost nothing. Mod files are
// untrusted: every count is checked against the file's size, and anything unexpected throws InvalidDataException.
// Checked by AnimationRetarget.SelfCheck.
internal sealed class HavokTagfile
{
    private const uint MagicStart = 0xCAB00D1E;
    private const uint MagicEnd = 0xD011FACE;
    private const int MaxDepth = 8;

    // The kinds of record in a file, and of member in a class. A member's type may add Array or Tuple.
    private enum Record { FileInfo = 1, Class = 2, Object = 3, NamedObject = 4, End = 7 }
    private const int Byte = 1, Int = 2, Real = 3, Vec4 = 4, Vec16 = 7, Reference = 8, Struct = 9, Text = 10, KindMask = 0xF, Array = 0x10, Tuple = 0x20;

    private sealed record Member(string Name, int Type, int TupleSize, string? ClassName);

    private sealed record Class(string Name, Member[] Members);

    private readonly byte[] data;
    private readonly int end;
    private readonly List<string?> strings = [string.Empty, null];
    private readonly List<Class> classes = [new(string.Empty, [])];
    private readonly List<HavokObject> objects = [];
    private int at;
    private int budget;

    // The objects in file order; a reference is an index into them, 0 for none.
    public IReadOnlyList<HavokObject> Objects => objects;

    // start, length: where the tagfile is in data. Ranges are positions in data itself.
    public HavokTagfile(byte[] data, int start, int length)
    {
        if (start < 0 || length < 8 || start > data.Length - length)
            throw new InvalidDataException("The Havok part is outside the file.");
        this.data = data;
        at = start;
        end = start + length;
        // Each value read takes a byte or more, but empty structs and tuples take none.
        budget = length;
        if (BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) != MagicStart || BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) != MagicEnd)
            throw new InvalidDataException("Not a Havok tagfile.");
        objects.Add(new HavokObject(string.Empty));
        while (true)
        {
            switch ((Record)ReadInt())
            {
                case Record.FileInfo:
                    // The game's own files are version 3; those mod tools write are often 5, which adds Havok's version
                    // and three 16-bit numbers.
                    var version = ReadInt();
                    if (version == 5)
                    {
                        ReadText();
                        Take(6);
                    }
                    else if (version != 3)
                    {
                        throw new InvalidDataException("An unknown Havok tagfile version.");
                    }
                    break;
                case Record.Class:
                    ReadClass();
                    break;
                case Record.Object or Record.NamedObject:
                    objects.Add(ReadObject(ClassAt(ReadInt()), 0));
                    break;
                case Record.End:
                    return;
                default:
                    throw new InvalidDataException("An unknown Havok record.");
            }
        }
    }

    // The object a member refers to, or null for none.
    public HavokObject? At(object? reference)
        => reference is int index && index > 0 && index < objects.Count ? objects[index] : null;

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > end - at)
            throw new InvalidDataException("The Havok part ends early.");
        at += count;
        return data.AsSpan(at - count, count);
    }

    // Seven bits a byte, the lowest first; the first byte's lowest bit is the sign.
    private int ReadInt()
    {
        var first = Take(1)[0];
        long value = (first >> 1) & 0x3F;
        var next = first;
        for (var shift = 6; (next & 0x80) != 0; shift += 7)
        {
            if (shift > 34)
                throw new InvalidDataException("A Havok number is too long.");
            next = Take(1)[0];
            value |= (long)(next & 0x7F) << shift;
        }
        return unchecked((int)((first & 1) != 0 ? -value : value));
    }

    private int ReadCount()
    {
        var count = ReadInt();
        if (count < 0 || (budget -= count) < 0)
            throw new InvalidDataException("A Havok array is larger than its file.");
        return count;
    }

    // A new string, or the number of an earlier one as a negative.
    private string? ReadText()
    {
        var length = ReadInt();
        if (length <= 0)
            return length > -strings.Count ? strings[-length] : throw new InvalidDataException("An unknown Havok string.");
        var text = Encoding.UTF8.GetString(Take(length));
        strings.Add(text);
        return text;
    }

    private Class ClassAt(int index)
        => index > 0 && index < classes.Count ? classes[index] : throw new InvalidDataException("An unknown Havok class.");

    private void ReadClass()
    {
        var name = ReadText() ?? string.Empty;
        ReadInt(); // The class version.
        var parent = ReadInt();
        var members = new List<Member>(parent == 0 ? [] : ClassAt(parent).Members);
        for (var left = ReadCount(); left > 0; left--)
        {
            var member = ReadText() ?? string.Empty;
            var type = ReadInt();
            var tuple = (type & Tuple) != 0 ? ReadCount() : 0;
            members.Add(new Member(member, type, tuple, (type & KindMask) is Reference or Struct ? ReadText() : null));
        }
        classes.Add(new Class(name, [.. members]));
    }

    private bool[] ReadPresent(int count)
    {
        var bits = Take((count + 7) / 8);
        var present = new bool[count];
        for (var index = 0; index < count; index++)
            present[index] = (bits[index / 8] >> (index % 8) & 1) != 0;
        return present;
    }

    private HavokObject ReadObject(Class type, int depth)
    {
        if (depth > MaxDepth)
            throw new InvalidDataException("Havok structs are nested too deep.");
        var read = new HavokObject(type.Name);
        var present = ReadPresent(type.Members.Length);
        for (var index = 0; index < present.Length; index++)
            if (present[index])
                read.Values[type.Members[index].Name] = ReadMember(type.Members[index], depth);
        return read;
    }

    private object? ReadMember(Member member, int depth)
        => (member.Type & Array) != 0 ? ReadValues(member, ReadCount(), depth)
            : (member.Type & Tuple) != 0 ? ReadValues(member, member.TupleSize, depth)
            : (member.Type & KindMask) switch
            {
                Byte => (int)Take(1)[0],
                Struct => ReadObject(StructOf(member), depth + 1),
                var kind => ReadOne(kind),
            };

    private Class StructOf(Member member)
        => classes.FirstOrDefault(type => type.Name == member.ClassName) ?? throw new InvalidDataException("An unknown Havok struct.");

    private object? ReadOne(int kind) => kind switch
    {
        Int or Reference => ReadInt(),
        Real => BinaryPrimitives.ReadSingleLittleEndian(Take(4)),
        >= Vec4 and <= Vec16 => ReadVectors(1, kind),
        Text => ReadText(),
        _ => throw new InvalidDataException("An unknown Havok member."),
    };

    private HavokVectors ReadVectors(int count, int kind)
    {
        var vectors = new HavokVectors(at, count, (kind - Vec4 + 1) * 4);
        Take(checked(count * vectors.Width * sizeof(float)));
        return vectors;
    }

    // An array's values. Integers follow their size in bytes, and structs are kept member by member: which members are
    // there, then each one's values for the whole array.
    private object ReadValues(Member member, int count, int depth)
    {
        var kind = member.Type & KindMask;
        if (kind == Byte)
        {
            var from = at;
            Take(count);
            return new Range(from, from + count);
        }
        if (kind is >= Vec4 and <= Vec16)
            return ReadVectors(count, kind);
        var values = new object?[count];
        if (kind == Struct)
        {
            if (depth > MaxDepth)
                throw new InvalidDataException("Havok structs are nested too deep.");
            var type = StructOf(member);
            var structs = new HavokObject[count];
            for (var index = 0; index < count; index++)
                values[index] = structs[index] = new HavokObject(type.Name);
            var present = ReadPresent(type.Members.Length);
            for (var index = 0; index < present.Length; index++)
            {
                if (!present[index])
                    continue;
                var inner = type.Members[index];
                // An array of arrays keeps each with its own count.
                var column = (inner.Type & (Array | Tuple)) == 0 ? ReadValues(inner, count, depth + 1) : null;
                for (var item = 0; item < count; item++)
                    structs[item].Values[inner.Name] = column switch
                    {
                        object?[] kept => kept[item],
                        Range bytes => (int)data[bytes.Start.Value + item],
                        HavokVectors vectors => new HavokVectors(vectors.Position(item), 1, vectors.Width),
                        _ => ReadMember(inner, depth + 1),
                    };
            }
            return values;
        }
        if (kind == Int)
            ReadInt();
        for (var index = 0; index < count; index++)
            values[index] = ReadOne(kind);
        return values;
    }
}

// Count vectors of Width floats each, from Start in the file.
internal sealed record HavokVectors(int Start, int Count, int Width)
{
    public int Position(int index) => Start + index * Width * sizeof(float);
}

// One Havok object or struct: its class name and the members the file gives it.
internal sealed record HavokObject(string ClassName)
{
    public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);

    public int Int(string member) => Values.GetValueOrDefault(member) is int value ? value : 0;

    public T[] List<T>(string member) => Values.GetValueOrDefault(member) is object?[] values ? [.. values.OfType<T>()] : [];
}
