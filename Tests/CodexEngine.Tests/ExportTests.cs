using System.Buffers.Binary;
using CodexEngine.Export;
using CodexEngine.Import;

namespace CodexEngine.Tests;

/// <summary>The rules of an export: which files go along, what a project's file may say, the icon. No publish is made here.</summary>
static class ExportTests
{
    static bool Fits(string pattern, string path) => new FilePatterns(pattern).Match(path);

    [Test]
    public static void PatternsNameFilesAndFolders()
    {
        Check.That(Fits("*.psd", "a.psd") && Fits("*.psd", "Textures/Wood/a.PSD") && !Fits("*.psd", "a.psd.png"), "a pattern with no slash is a name in any folder, in capitals or not");
        Check.That(Fits("Maps/*.json", "Maps/a.json") && !Fits("Maps/*.json", "Maps/Old/a.json") && !Fits("Maps/*.json", "Content/Maps/a.json"), "one with a slash starts at the top, and * stays in its folder");
        Check.That(Fits("Maps/", "Maps/Old/a.json") && !Fits("Maps/", "Maps.json"), "a slash at the end is all of a folder");
        Check.That(Fits("Maps/**/a.json", "Maps/a.json") && Fits("Maps/**/a.json", "Maps/x/y/a.json"), "** is any folders, or none");
        Check.That(Fits("a?.txt", "ab.txt") && !Fits("a?.txt", "a.txt"), "? is one letter");
        Check.That(Fits("**", "x/y") && !new FilePatterns().Match("x"), "** is everything, no pattern is nothing");
        var tools = new FilePatterns(ExportSettings.ToolFiles);
        Check.That(tools.Match("Meshes/import.json") && tools.Match(".codex/a") && tools.Match("a/.git/b") && !tools.Match("Meshes/a.modelinfo.json"), "tool files stay out, baked ones go along");
        Check.That(!tools.Match("a.timeline.json") && !tools.Match("a.meshmaterials.json") && !tools.Match("a.material.json") && !tools.Match("Effects/a.cfx") && !tools.Match("Films/a.mpg") && !tools.Match("UI/Game.gumx"), "what the engine reads goes along");
    }

    internal static ExportSettings Settings(string json)
    {
        string folder = Directory.CreateTempSubdirectory("codex-export-test").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, ImportProject.FileName), json);
            return ExportSettings.Load(ImportProject.Load(folder));
        }
        finally { Directory.Delete(folder, true); }
    }

    internal static bool Refused(string json)
    {
        try { Settings(json); return false; }
        catch (InvalidDataException) { return true; }
    }

    [Test]
    public static void SettingsAreFilledIn()
    {
        var plain = Settings("""{ "Name": "Kite", "Build": "Game/Kite.csproj" }""");
        Check.That(plain.Project == "Game/Kite.csproj" && plain.Product == "Kite" && plain.Scenes == SceneExport.Baked && plain.CopyContent && plain.VcRuntime == VcRuntimeExport.Require, "without \"Export\" the rest of the file says it");
        Check.That(Settings("""{ "Name": "Kite", "Bake": "tool {scene}" }""").Scenes == SceneExport.Own, "a game with a bake of its own names what it makes");
        var said = Settings("""{ "Name": "Kite", "Export": { "Product": "Kites", "Scenes": "Source", "VcRuntime": "AppLocal", /* why */ "Zip": true, } }""");
        Check.That(said.Product == "Kites" && said.Scenes == SceneExport.Source && said.VcRuntime == VcRuntimeExport.AppLocal && said.Zip, "what is said counts");
        Check.That(Refused("""{ "Name": "Kite", "Export": { "Prodct": "Kites" } }"""), "a misspelt key is refused");
        Check.That(Refused("""{ "Name": "Kite", "Export": { "Scenes": "Some" } }"""), "a value that is none is refused");
    }

    [Test]
    public static void APictureBecomesAnIcon()
    {
        const int side = 64;
        var pixels = new byte[side * side * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 200; pixels[i + 3] = 255; }
        byte[] icon = IconFile.FromPng(PngImage(side, pixels));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(icon.AsSpan(4));
        Check.That(BinaryPrimitives.ReadUInt16LittleEndian(icon.AsSpan(2)) == 1 && count == 7, "an icon with the sizes up to the picture's own");
        int end = 6 + 16 * count;
        for (int i = 0; i < count; i++)
        {
            var entry = icon.AsSpan(6 + 16 * i, 16);
            int bytes = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]), at = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
            Check.That(at == end, "the pictures follow each other");
            Check.That(BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(at)) == 40 && BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(at + 4)) == entry[0] && BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(at + 8)) == entry[1] * 2, "a bitmap with its mask");
            // (blue, green, red)
            Check.That(icon[at + 40] == 0 && Math.Abs(icon[at + 42] - 200) <= 1 && icon[at + 43] == 255, "the colour is kept");
            end = at + bytes;
        }
        Check.That(end == icon.Length, "and nothing is left over");
        bool refused = false;
        try { IconFile.FromPng([1, 2, 3]); } catch (InvalidDataException) { refused = true; }
        Check.That(refused, "what is no picture is refused");
    }

    internal static byte[] PngImage(int side, byte[] rgba)
    {
        var made = new MemoryStream();
        made.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, side); BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), side); head[8] = 8; head[9] = 6;
        Chunk("IHDR", head);
        var packed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            for (int y = 0; y < side; y++) { z.WriteByte(0); z.Write(rgba, y * side * 4, side * 4); }
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
        return made.ToArray();

        void Chunk(string name, byte[] data)
        {
            Span<byte> four = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(four, data.Length); made.Write(four);
            byte[] whole = [.. System.Text.Encoding.ASCII.GetBytes(name), .. data];
            made.Write(whole);
            uint crc = uint.MaxValue;
            foreach (byte b in whole) { crc ^= b; for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320u : crc >> 1; }
            BinaryPrimitives.WriteUInt32BigEndian(four, ~crc); made.Write(four);
        }
    }

    [Test]
    public static void ProgramsAreRead()
    {
        string own = typeof(ExportTests).Assembly.Location;
        Check.That(PortableExecutable.IsVcRuntime("VCRUNTIME140_1.dll") && PortableExecutable.IsVcRuntime("msvcp140.dll") && !PortableExecutable.IsVcRuntime("ucrtbase.dll"), "what Windows does not bring");
        Check.That(!PortableExecutable.IsWindowed(own), "a console program is known");
        Check.That(PortableExecutable.Constant(own, "CodexEngine.Tests", "NoSuchType", "Nothing") == null, "a type that is not there has no constant");
        Check.That(PortableExecutable.Imports([1, 2, 3]).Count == 0, "what is no program needs nothing");
    }
}
