using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CodexEngine.Saves;

/// <summary>Unmanaged structs as their bytes, for the services' parts of a save.</summary>
public static class SaveBytes
{
    /// <summary>A struct's bytes written as they are.</summary>
    public static void WriteRaw<T>(BinaryWriter w, T value) where T : unmanaged => w.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1)));

    /// <summary>A struct read as written by <see cref="WriteRaw{T}"/>.</summary>
    public static T ReadRaw<T>(BinaryReader r) where T : unmanaged
    {
        T value = default;
        r.ReadBytes(Unsafe.SizeOf<T>()).AsSpan().CopyTo(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1)));
        return value;
    }
}

/// <summary>
/// A hash of what a save's indices point into (the names and order of factions, homes, items...), made the same way at the write
/// and at the load: a game puts it in its header and treats a save of another hash as made with other content. FNV-1a 64; start
/// from <see cref="Start"/>.
/// </summary>
public struct ContentHash
{
    public ulong Value;
    public static ContentHash Start => new() { Value = 14695981039346656037 };

    public void Add(ulong v) { for (int i = 0; i < 8; i++) { Value ^= (byte)(v >> (8 * i)); Value *= 1099511628211; } }

    /// <summary>The length, then each character (null: a length of -1).</summary>
    public void Add(string s) { Add((ulong)(s?.Length ?? -1)); if (s != null) foreach (char c in s) Add((ulong)c); }
}

/// <summary>The files of a save slot: the save, the one before it (<c>.bak</c>), one that could not be read (<c>.bad</c>).</summary>
public static class SaveSlot
{
    public static string BackupOf(string path) => path + ".bak";
    public static string BadOf(string path) => path + ".bad";

    /// <summary>Writes the bytes whole or not at all: beside the slot first (<c>.new</c>), then moved into its place, the save that
    /// was there kept as the backup unless told not to. Makes the folder. Fits any file a crash must not cut short (a JSON profile).</summary>
    public static void Write(string path, byte[] bytes, bool backup = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        var temp = path + ".new";
        File.WriteAllBytes(temp, bytes);
        if (backup && File.Exists(path)) File.Copy(path, BackupOf(path), overwrite: true);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Sets a save that cannot be read aside, so the next one written does not replace the only copy. Where it is now, or why
    /// it was not moved; never throws for the file system's reasons.</summary>
    public static string SetAside(string path)
    {
        string bad = BadOf(path);
        try { if (File.Exists(path)) File.Move(path, bad, overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { bad = "(not moved: " + e.Message + ")"; }
        return bad;
    }
}
