using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Modal.Core.Mac;

/// <summary>Which processors a Mac program or library is made for, read from its header.</summary>
public static class MacBinary
{
    public static IReadOnlyList<Architecture> Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var bytes = new byte[4096];
            return Read(bytes.AsSpan(0, file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<Architecture>();
        }
    }

    /// <summary>Empty when it isn't a Mach-O file.</summary>
    public static IReadOnlyList<Architecture> Read(ReadOnlySpan<byte> bytes)
    {
        var found = new List<Architecture>();
        if (bytes.Length < 8) return found;
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes) is 0xFEEDFACF or 0xFEEDFACE)
        {
            Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]));
            return found;
        }
        // One file for several processors: big-endian, a table with each one's part. (Java's .class files start with the
        // same number; theirs is a version there, never as small as a count of processors.)
        if (BinaryPrimitives.ReadUInt32BigEndian(bytes) != 0xCAFEBABE) return found;
        var count = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
        if (count > 16) return found;
        for (var i = 0; i < count && 8 + i * 20 + 4 <= bytes.Length; i++) Add(BinaryPrimitives.ReadUInt32BigEndian(bytes[(8 + i * 20)..]));
        return found;

        void Add(uint processor)
        {
            if (processor == 0x01000007) found.Add(Architecture.X64);
            else if (processor == 0x0100000C) found.Add(Architecture.Arm64);
            else if (processor == 7) found.Add(Architecture.X86);
        }
    }
}
