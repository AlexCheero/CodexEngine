using System.Buffers.Binary;
using System.Text;

namespace CodexEngine.Export;

/// <summary>What the native libraries of Linux and macOS say of the systems they run on, read from the files: none is loaded.</summary>
public static class NativeFiles
{
    /// <summary>The newest glibc a library of Linux names, or null when it names none.</summary>
    public static Version Glibc(byte[] file)
    {
        Version newest = null;
        if (!file.AsSpan().StartsWith("\x7f"u8 + "ELF"u8)) return null;
        var word = "GLIBC_"u8;
        for (int at = 0; ;)
        {
            int next = file.AsSpan(at).IndexOf(word);
            if (next < 0) return newest;
            int from = at = at + next + word.Length;
            while (at < file.Length && (char.IsAsciiDigit((char)file[at]) || file[at] == '.')) at++;
            if (Version.TryParse(Encoding.ASCII.GetString(file, from, at - from), out var version) && (newest == null || version > newest)) newest = version;
        }
    }

    /// <summary>The file is a program or library of macOS or iOS.</summary>
    public static bool IsMachO(ReadOnlySpan<byte> file) => file.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(file) is 0xCFFAEDFE or 0xCAFEBABE;

    /// <summary>The oldest macOS a program or library for Apple's processors runs on, or null when it does not say.</summary>
    public static Version MacOS(byte[] file)
    {
        if (!IsMachO(file)) return null;
        var data = file.AsSpan();
        if (BinaryPrimitives.ReadUInt32BigEndian(data) == 0xCAFEBABE)
        {
            // (one for several processors: a table, each entry with the place of its own)
            bool found = false;
            for (int i = 0; file.Length >= 28 && i < Math.Min(16, BinaryPrimitives.ReadInt32BigEndian(data[4..])) && 8 + 20 * i + 20 <= file.Length; i++)
            {
                var entry = data[(8 + 20 * i)..];
                int from = BinaryPrimitives.ReadInt32BigEndian(entry[8..]), size = BinaryPrimitives.ReadInt32BigEndian(entry[12..]);
                if (BinaryPrimitives.ReadUInt32BigEndian(entry) != 0x0100000C || from < 0 || size < 0 || (long)from + size > file.Length) continue;
                data = data.Slice(from, size);
                found = true;
                break;
            }
            if (!found) return null;
        }
        if (data.Length < 32) return null;
        int commands = BinaryPrimitives.ReadInt32LittleEndian(data[16..]), at = 32;
        for (int i = 0; i < commands && at + 16 <= data.Length; i++)
        {
            uint command = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(data[(at + 4)..]);
            // LC_BUILD_VERSION: the platform, then the version; the older LC_VERSION_MIN_MACOSX: the version
            int place = command == 0x32 && BinaryPrimitives.ReadInt32LittleEndian(data[(at + 8)..]) == 1 ? at + 12 : command == 0x24 ? at + 8 : 0;
            if (place > 0) { uint v = BinaryPrimitives.ReadUInt32LittleEndian(data[place..]); return new((int)(v >> 16), (int)(v >> 8 & 255)); }
            if (size < 8 || size > data.Length - at) return null;
            at += size;
        }
        return null;
    }
}
