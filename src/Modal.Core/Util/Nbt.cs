using System.Buffers.Binary;
using System.Text;

namespace Modal.Core.Util;

/// <summary>
/// A minimal reader/writer for Minecraft's uncompressed NBT (Named Binary Tag) format, enough for files
/// like servers.dat. Compounds are ordered dictionaries; lists remember their element type.
/// </summary>
public sealed class NbtCompound : List<KeyValuePair<string, object>>
{
    public object? this[string name]
    {
        get => this.FirstOrDefault(p => p.Key == name).Value;
        set
        {
            var i = FindIndex(p => p.Key == name);
            if (value is null)
            {
                if (i >= 0) RemoveAt(i);
            }
            else if (i >= 0)
            {
                this[i] = new(name, value);
            }
            else
            {
                Add(new(name, value));
            }
        }
    }

    public string? GetString(string name) => this[name] as string;
}

public sealed class NbtList : List<object>
{
    public NbtList(byte elementType) => ElementType = elementType;

    public byte ElementType { get; set; }
}

public static class Nbt
{
    private const byte End = 0, Byte = 1, Short = 2, Int = 3, Long = 4, Float = 5, Double = 6, ByteArray = 7,
        String = 8, List = 9, Compound = 10, IntArray = 11, LongArray = 12;

    /// <summary>How deep tags may nest (Minecraft's own limit): deeper is a broken or hostile file, not a world.</summary>
    private const int MaxDepth = 512;

    /// <summary>How many tags one file may hold, so a small file can't make Modal build millions of objects.</summary>
    private const int MaxTags = 4_000_000;

    /// <summary>
    /// Reads NBT. Files come from game folders, which the game (and its mods) write: a file nesting too deep, holding
    /// too many tags or claiming more data than it has is refused with <see cref="InvalidDataException"/>.
    /// </summary>
    public static NbtCompound Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var type = reader.ReadByte();
        if (type != Compound) throw new InvalidDataException("NBT data must start with a compound tag.");
        ReadString(reader); // root name, usually empty
        var tags = 0;
        return (NbtCompound)ReadPayload(reader, Compound, 0, ref tags);
    }

    /// <summary>A length read from the file, checked against what's left of it (each item taking <paramref name="size"/> bytes).</summary>
    private static int ReadLength(BinaryReader r, int size)
    {
        var length = ReadInt(r);
        if (length < 0) throw new InvalidDataException("Negative NBT length.");
        var stream = r.BaseStream;
        if (stream.CanSeek && (long)length * size > stream.Length - stream.Position)
            throw new InvalidDataException("NBT length past the end of the data.");
        return length;
    }

    public static void Write(Stream stream, NbtCompound root)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Compound);
        WriteString(writer, "");
        WritePayload(writer, root);
    }

    public static byte TagType(object value) => value switch
    {
        byte or sbyte or bool => Byte,
        short => Short,
        int => Int,
        long => Long,
        float => Float,
        double => Double,
        byte[] => ByteArray,
        string => String,
        NbtList => List,
        NbtCompound => Compound,
        int[] => IntArray,
        long[] => LongArray,
        _ => throw new ArgumentException($"{value.GetType().Name} can't be stored in NBT."),
    };

    private static object ReadPayload(BinaryReader r, byte type, int depth, ref int tags)
    {
        if (depth > MaxDepth) throw new InvalidDataException("NBT nested too deep.");
        if (++tags > MaxTags) throw new InvalidDataException("Too many NBT tags.");
        switch (type)
        {
            case Byte: return r.ReadByte();
            case Short: return BinaryPrimitives.ReadInt16BigEndian(r.ReadBytes(2));
            case Int: return BinaryPrimitives.ReadInt32BigEndian(r.ReadBytes(4));
            case Long: return BinaryPrimitives.ReadInt64BigEndian(r.ReadBytes(8));
            case Float: return BinaryPrimitives.ReadSingleBigEndian(r.ReadBytes(4));
            case Double: return BinaryPrimitives.ReadDoubleBigEndian(r.ReadBytes(8));
            case ByteArray: return r.ReadBytes(ReadLength(r, 1));
            case String: return ReadString(r);
            case List:
            {
                var elementType = r.ReadByte();
                var count = ReadLength(r, elementType == End ? 0 : 1);
                var list = new NbtList(elementType);
                for (var i = 0; i < count; i++) list.Add(ReadPayload(r, elementType, depth + 1, ref tags));
                return list;
            }
            case Compound:
            {
                var compound = new NbtCompound();
                while (true)
                {
                    var childType = r.ReadByte();
                    if (childType == End) return compound;
                    var name = ReadString(r);
                    compound.Add(new(name, ReadPayload(r, childType, depth + 1, ref tags)));
                }
            }
            case IntArray:
            {
                var values = new int[ReadLength(r, 4)];
                for (var i = 0; i < values.Length; i++) values[i] = ReadInt(r);
                return values;
            }
            case LongArray:
            {
                var values = new long[ReadLength(r, 8)];
                for (var i = 0; i < values.Length; i++) values[i] = BinaryPrimitives.ReadInt64BigEndian(r.ReadBytes(8));
                return values;
            }
            default:
                throw new InvalidDataException($"Unknown NBT tag type {type}.");
        }
    }

    private static void WritePayload(BinaryWriter w, object value)
    {
        Span<byte> buffer = stackalloc byte[8];
        switch (value)
        {
            case bool b: w.Write((byte)(b ? 1 : 0)); break;
            case byte b: w.Write(b); break;
            case sbyte b: w.Write((byte)b); break;
            case short s: BinaryPrimitives.WriteInt16BigEndian(buffer, s); w.Write(buffer[..2]); break;
            case int i: WriteInt(w, i); break;
            case long l: BinaryPrimitives.WriteInt64BigEndian(buffer, l); w.Write(buffer); break;
            case float f: BinaryPrimitives.WriteSingleBigEndian(buffer, f); w.Write(buffer[..4]); break;
            case double d: BinaryPrimitives.WriteDoubleBigEndian(buffer, d); w.Write(buffer); break;
            case byte[] bytes: WriteInt(w, bytes.Length); w.Write(bytes); break;
            case string s: WriteString(w, s); break;
            case NbtList list:
                w.Write(list.Count == 0 ? list.ElementType : TagType(list[0]));
                WriteInt(w, list.Count);
                foreach (var item in list) WritePayload(w, item);
                break;
            case NbtCompound compound:
                foreach (var (name, child) in compound)
                {
                    w.Write(TagType(child));
                    WriteString(w, name);
                    WritePayload(w, child);
                }
                w.Write(End);
                break;
            case int[] ints:
                WriteInt(w, ints.Length);
                foreach (var i in ints) WriteInt(w, i);
                break;
            case long[] longs:
                WriteInt(w, longs.Length);
                foreach (var l in longs) { BinaryPrimitives.WriteInt64BigEndian(buffer, l); w.Write(buffer); }
                break;
            default:
                throw new ArgumentException($"{value.GetType().Name} can't be stored in NBT.");
        }
    }

    private static int ReadInt(BinaryReader r) => BinaryPrimitives.ReadInt32BigEndian(r.ReadBytes(4));

    private static void WriteInt(BinaryWriter w, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        w.Write(buffer);
    }

    // NBT strings are Java's "modified UTF-8" (DataOutput.writeUTF) with a 2-byte length. It differs from UTF-8 for NUL
    // (C0 80) and for anything outside the BMP, such as emoji: each UTF-16 half is written on its own as 3 bytes.
    // Minecraft refuses a 4-byte UTF-8 sequence, and then throws away the whole file (servers.dat: every saved server).
    internal static string ReadString(BinaryReader r)
    {
        var length = BinaryPrimitives.ReadUInt16BigEndian(r.ReadBytes(2));
        return DecodeModifiedUtf8(r.ReadBytes(length));
    }

    internal static void WriteString(BinaryWriter w, string value)
    {
        var bytes = EncodeModifiedUtf8(value);
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, (ushort)bytes.Length);
        w.Write(buffer);
        w.Write(bytes);
    }

    /// <summary>Java's modified UTF-8, cut at a whole character so it fits the 65,535-byte limit.</summary>
    internal static byte[] EncodeModifiedUtf8(string value)
    {
        var bytes = new List<byte>(value.Length);
        foreach (var c in value)
        {
            var size = c is >= '\u0001' and <= '\u007F' ? 1 : c <= '߿' ? 2 : 3;
            if (bytes.Count + size > ushort.MaxValue) break;
            if (size == 1)
            {
                bytes.Add((byte)c);
            }
            else if (size == 2)
            {
                bytes.Add((byte)(0xC0 | (c >> 6)));
                bytes.Add((byte)(0x80 | (c & 0x3F)));
            }
            else
            {
                bytes.Add((byte)(0xE0 | (c >> 12)));
                bytes.Add((byte)(0x80 | ((c >> 6) & 0x3F)));
                bytes.Add((byte)(0x80 | (c & 0x3F)));
            }
        }
        return bytes.ToArray();
    }

    /// <summary>
    /// Reads Java's modified UTF-8. A plain 4-byte UTF-8 character (written by older Modal versions) is read too, so
    /// it's written back correctly; anything malformed becomes U+FFFD.
    /// </summary>
    internal static string DecodeModifiedUtf8(byte[] bytes)
    {
        var text = new StringBuilder(bytes.Length);
        for (var i = 0; i < bytes.Length;)
        {
            var b = bytes[i];
            if (b < 0x80)
            {
                text.Append((char)b);
                i++;
            }
            else if ((b & 0xE0) == 0xC0 && i + 1 < bytes.Length && (bytes[i + 1] & 0xC0) == 0x80)
            {
                text.Append((char)(((b & 0x1F) << 6) | (bytes[i + 1] & 0x3F)));
                i += 2;
            }
            else if ((b & 0xF0) == 0xE0 && i + 2 < bytes.Length && (bytes[i + 1] & 0xC0) == 0x80 && (bytes[i + 2] & 0xC0) == 0x80)
            {
                text.Append((char)(((b & 0x0F) << 12) | ((bytes[i + 1] & 0x3F) << 6) | (bytes[i + 2] & 0x3F)));
                i += 3;
            }
            else if ((b & 0xF8) == 0xF0 && i + 3 < bytes.Length && (bytes[i + 1] & 0xC0) == 0x80 && (bytes[i + 2] & 0xC0) == 0x80 && (bytes[i + 3] & 0xC0) == 0x80)
            {
                var cp = ((b & 0x07) << 18) | ((bytes[i + 1] & 0x3F) << 12) | ((bytes[i + 2] & 0x3F) << 6) | (bytes[i + 3] & 0x3F);
                text.Append(cp <= 0x10FFFF ? char.ConvertFromUtf32(cp) : "�");
                i += 4;
            }
            else
            {
                text.Append('�');
                i++;
            }
        }
        return text.ToString();
    }
}
