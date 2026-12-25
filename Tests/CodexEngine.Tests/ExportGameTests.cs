using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexEngine.Export;
using CodexEngine.Import;

namespace CodexEngine.Tests;

/// <summary>An export from end to end with a stand-in for dotnet: a script that says what a project is and copies a made-up publish. Nothing is built.</summary>
static class ExportGameTests
{
    /// <summary>A small program or library of Windows, 64 bit: its one section holds the tables of the libraries it needs, at its start and at first use.</summary>
    static byte[] Program(bool windowed, string[] imports = null, string[] later = null)
    {
        const int raw = 0x400, rva = 0x1000;
        var section = new byte[0x400];
        int text = 0x200, at = 0;
        int Name(string s) { int here = text; Encoding.ASCII.GetBytes(s).CopyTo(section, text); text += s.Length + 1; return rva + here; }
        foreach (string s in imports ?? []) { BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(at + 12), Name(s)); at += 20; }
        int delayed = 0x100; at = delayed;
        foreach (string s in later ?? []) { BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(at + 4), Name(s)); at += 32; }
        var file = new byte[raw + section.Length];
        var to = file.AsSpan();
        file[0] = (byte)'M'; file[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(to[0x3c..], 0x80);
        file[0x80] = (byte)'P'; file[0x81] = (byte)'E';
        var coff = to[0x84..];
        BinaryPrimitives.WriteUInt16LittleEndian(coff, 0x8664); BinaryPrimitives.WriteUInt16LittleEndian(coff[2..], 1); BinaryPrimitives.WriteUInt16LittleEndian(coff[16..], 240); BinaryPrimitives.WriteUInt16LittleEndian(coff[18..], 0x22);
        var head = coff[20..];
        BinaryPrimitives.WriteUInt16LittleEndian(head, 0x20b);
        BinaryPrimitives.WriteInt32LittleEndian(head[32..], 0x1000); BinaryPrimitives.WriteInt32LittleEndian(head[36..], 0x200); BinaryPrimitives.WriteInt32LittleEndian(head[56..], 0x2000); BinaryPrimitives.WriteInt32LittleEndian(head[60..], raw);
        BinaryPrimitives.WriteUInt16LittleEndian(head[68..], (ushort)(windowed ? 2 : 3)); BinaryPrimitives.WriteInt32LittleEndian(head[108..], 16);
        if (imports != null) { BinaryPrimitives.WriteInt32LittleEndian(head[120..], rva); BinaryPrimitives.WriteInt32LittleEndian(head[124..], 0x100); }
        if (later != null) { BinaryPrimitives.WriteInt32LittleEndian(head[(112 + 13 * 8)..], rva + delayed); BinaryPrimitives.WriteInt32LittleEndian(head[(116 + 13 * 8)..], 0x100); }
        var row = head[240..];
        ".data"u8.CopyTo(row);
        BinaryPrimitives.WriteInt32LittleEndian(row[8..], section.Length); BinaryPrimitives.WriteInt32LittleEndian(row[12..], rva); BinaryPrimitives.WriteInt32LittleEndian(row[16..], section.Length); BinaryPrimitives.WriteInt32LittleEndian(row[20..], raw);
        section.CopyTo(file, raw);
        return file;
    }

    [Test]
    public static void TheLibrariesANativeOneNeedsAreRead()
    {
        var file = Program(true, ["KERNEL32.dll", "VCRUNTIME140.dll"], ["d3d12.dll"]);
        Check.That(PortableExecutable.Imports(file).SequenceEqual(["KERNEL32.dll", "VCRUNTIME140.dll", "d3d12.dll"]), "those at the start and those at first use");
        Check.That(PortableExecutable.Imports(Program(false)).Count == 0, "one that needs none");
        Check.That(PortableExecutable.Imports(File.ReadAllBytes(typeof(ExportGameTests).Assembly.Location)).Count == 0, "a .NET assembly");
    }

    /// <summary>A library that is damaged says less, or nothing; it does not end the export with an odd word.</summary>
    [Test]
    public static void ADamagedLibraryIsNoTrouble()
    {
        var file = Program(true, ["KERNEL32.dll", "VCRUNTIME140.dll"], ["d3d12.dll"]);
        for (int length = 0; length <= file.Length; length += length < 0x400 ? 7 : 3) PortableExecutable.Imports(file[..length]);
        var random = new Random(4);
        for (int i = 0; i < 4000; i++)
        {
            var bad = (byte[])file.Clone();
            for (int k = random.Next(1, 4); k > 0; k--) bad[random.Next(4) == 0 ? random.Next(bad.Length) : 0x400 + random.Next(0x140)] = (byte)random.Next(256);
            PortableExecutable.Imports(bad);
        }
    }

    // ---------------------------------------------------------------- the export
    /// <summary>A project, a publish of it as it would be, and NuGet's folder.</summary>
    internal sealed class Yard : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("codex-export-game").FullName;
        public readonly List<string> Log = new();
        public string Game => Path.Combine(Root, "Game");
        public string DotNet => Path.Combine(Root, "dotnet");
        public string Output = "WinExe";
        public int Ends;
        /// <summary>What the publish does besides, in the project's folder.</summary>
        public string During = ":";

        public Yard()
        {
            Write("Game/Kite/Kite.csproj", "<Project />");
            foreach (string f in new[] { "Meshes/a.brm", "Meshes/a.psd", "Notes/todo.txt", "Scenes/town/scene.json", "Baked/Scenes/town/town.bin", "Levels/own.bin", ".git/x" }) Write("Game/Content/" + f, "content of " + f);
            Write("publish/Kite.exe", Program(true)); Write("publish/Kite.pdb", "symbols"); Write("publish/sub/Lib.pdb", "more symbols");
            Write("publish/native.dll", Program(true, ["VCRUNTIME140.dll", "KERNEL32.dll"]));
            foreach (string f in new[] { "createdump.exe", "codex-bake.dll", "CodexEngine.ShaderCompiler.exe", "engine.lib", "extra/keep.dat" }) Write("publish/" + f, f);
            Write("publish/Content/Meshes/a.psd", "content of Meshes/a.psd"); Write("publish/Content/Effects/stock.cfx", "the engine's own"); Write("publish/Content/Licenses/engine.txt", "engine licence");
            Write("publish/Kite.deps.json", """
                {"libraries": {"Kite/1.0.0": {"type": "project"}, "Two.Texts/1.2.0": {"type": "package"}, "Silent/2.0.0": {"type": "package"}, "Gone/3.0.0": {"type": "package"},
                "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.0": {"type": "runtimepack"}}}
                """);
            Write("nuget/two.texts/1.2.0/two.texts.nuspec", """<package xmlns="urn:x"><metadata><license type="expression">MIT</license><copyright>Someone 2020</copyright><projectUrl>https://example.com/two</projectUrl></metadata></package>""");
            Write("nuget/two.texts/1.2.0/LICENSE", "MIT text"); Write("nuget/two.texts/1.2.0/licenses/zlib/LICENSE.txt", "zlib text"); Write("nuget/two.texts/1.2.0/licenses/png/LICENSE.txt", "png text"); Write("nuget/two.texts/1.2.0/readme.md", "no licence");
            Write("nuget/silent/2.0.0/silent.nuspec", """<package><metadata><license type="file">x</license><licenseUrl>https://aka.ms/deprecateLicenseUrl</licenseUrl></metadata></package>""");
            Write("nuget/microsoft.netcore.app.runtime.win-x64/10.0.0/THIRD-PARTY-NOTICES.TXT", "notices of .NET"); Write("nuget/microsoft.netcore.app.runtime.win-x64/10.0.0/LICENSE.TXT", "MIT text");
            Write("assets.json", JsonSerializer.Serialize(new { packageFolders = new Dictionary<string, object> { [Path.Combine(Root, "nuget")] = new { } } }));
            Settings("""{ }""");
        }

        public void Settings(string export, string more = "") => Write("Game/codex.project.json", $$"""{ "Name": "Kite & Co", "Build": "Kite/Kite.csproj"{{more}}, "Export": {{export}} }""");
        public void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));
        public void Write(string path, byte[] bytes) { path = Path.Combine(Root, path); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllBytes(path, bytes); }
        public bool Has(string path) => File.Exists(Path.Combine(Game, path));
        public string Text(string path) => File.ReadAllText(Path.Combine(Game, path));

        void Script()
        {
            string properties = JsonSerializer.Serialize(new { Properties = new { OutputType = Output, AssemblyName = "Kite", Version = "1.0.0", ProjectAssetsFile = Path.Combine(Root, "assets.json") } });
            File.WriteAllText(DotNet, $"""
                #!/bin/sh
                echo "$*" >> "{Root}/calls"
                if [ "$1" = msbuild ]; then echo 'a line before'; echo '{properties}'; exit 0; fi
                [ "$1" = restore ] && exit 0
                case "$2" in */export/android/*) mkdir -p bin/Release && for f in game.apk game-Signed.apk game-Signed.aab; do echo $f > bin/Release/$f; done; exit 0;; esac
                case "$*" in *RuntimeIdentifier=osx-arm64*) echo host > "{Game}/.codex/export/machost";; esac
                program=Kite.exe; case "$*" in *RuntimeIdentifier=linux-x64*) program=Kite;; esac
                while [ "$1" != -o ]; do shift; done
                {During}
                mkdir -p "$2" && cp -r "{Root}/publish/." "$2" && echo published
                if grep -q "<CodexProgramAbove>true" "{Game}/.codex/export/export.targets" && [ -f "$2/$program" ]; then mv "$2/$program" "$2/.."; fi
                exit {Ends}
                """);
            File.SetUnixFileMode(DotNet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        public ExportResult Run()
        {
            Script(); Log.Clear();
            var project = ImportProject.Load(Game);
            return new GameExport(project, ExportSettings.Load(project), DotNet, line => { lock (Log) Log.Add(line); }).Run();
        }
        public string Fails()
        {
            try { Run(); return null; }
            catch (Exception e) when (e is InvalidDataException or IOException) { return e.Message; }
        }
        public int Command(params string[] args) { Script(); return ExportCommand.Run([.. args, "--project", Game, "--dotnet", DotNet]); }
        public void Dispose() => Directory.Delete(Root, true);
    }

    // (the stand-in is a shell script)
    internal static bool CanRun => !OperatingSystem.IsWindows();

    [Test]
    public static void AnExportIsWhatPlayersGet()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        yard.Settings("""{ "Symbols": true, "Zip": true, "Version": "2.1.0-beta", "Executable": "Kites", "Exclude": ["Notes/"], "Remove": ["extra/"], "Company": "A;B $(x)", "Before": ["echo baked > Content/Levels/fresh.bin"], "Required": ["Levels/fresh.bin"], "Properties": { "Extra": "1;2" }, "Notices": ["*.md"] }""");
        yard.Write("Game/FONT.md", "font terms");
        var made = yard.Run();
        string to = Path.Combine(yard.Game, "Export/Kites");
        Check.That(made.Folder == to && made.Program == Path.Combine(to, "Kites.exe") && File.Exists(made.Program) && made.Version == "2.1.0-beta", "the program under its name");
        string inside = Path.Combine(to, "Game");
        bool There(string f) => File.Exists(Path.Combine(inside, f));
        Check.That(Directory.GetFileSystemEntries(to).Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(["Game", "Kites.exe", GameExport.Requirements, GameExport.Manifest]), "the program is easy to find: " + string.Join(", ", Directory.GetFileSystemEntries(to)));
        Check.That(File.Exists(Path.Combine(yard.Game, ".codex/export/ProgramAbove.targets")), "what puts it there");
        Check.That(There("Content/Meshes/a.brm") && There("Content/Baked/Scenes/town/town.bin") && There("Content/Levels/fresh.bin") && There("Content/Effects/stock.cfx"), "the content, what was made before, and the engine's own");
        foreach (string f in new[] { "Content/Meshes/a.psd", "Content/Notes/todo.txt", "Content/Scenes/town/scene.json", "Content/.git/x", "Kite.exe", "Kites.exe", "Kite.pdb", "sub/Lib.pdb", "createdump.exe", "codex-bake.dll", "CodexEngine.ShaderCompiler.exe", "engine.lib", "extra/keep.dat" })
            Check.That(!There(f), f + " is not for players");
        Check.That(File.ReadAllText(to + "-symbols/sub/Lib.pdb") == "more symbols", "the symbols beside it");
        File.WriteAllText(to + "-symbols/sub/Old.pdb", "of a library it had once"); File.WriteAllText(to + "-symbols/notes.txt", "mine");
        yard.Run();
        Check.That(!File.Exists(to + "-symbols/sub/Old.pdb") && File.Exists(to + "-symbols/sub/Lib.pdb") && File.Exists(to + "-symbols/notes.txt"), "made again it has no old symbols, and loses nothing else");
        Check.That(File.ReadAllText(Path.Combine(to, GameExport.Requirements)).Contains(GameExport.VcRuntimeAddress), "what the PC needs is said");

        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(to, GameExport.Manifest)));
        var files = manifest.RootElement.GetProperty("Files").EnumerateArray().ToDictionary(f => f.GetProperty("Path").GetString());
        var on = Directory.GetFiles(to, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(to, f)).Where(f => f != GameExport.Manifest).ToArray();
        Check.That(files.Count == on.Length && made.Files == on.Length && made.Size == on.Sum(f => new FileInfo(Path.Combine(to, f)).Length), "every file is in the manifest");
        foreach (string f in on) Check.That(files[f].GetProperty("Sha256").GetString() == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(to, f)))).ToLowerInvariant(), f + "'s hash");
        Check.That(manifest.RootElement.GetProperty("Program").GetString() == "Kites.exe" && manifest.RootElement.GetProperty("Product").GetString() == "Kite & Co", "whose it is");

        using (var zip = ZipFile.OpenRead(made.Archive)) Check.That(Path.GetFileName(made.Archive) == "Kites-2.1.0-beta-win-x64.zip" && zip.Entries.All(e => e.FullName.StartsWith("Kites/")) && zip.Entries.Count(e => e.Name.Length > 0) == on.Length + 1, "the zip has it all in one folder");
        string targets = yard.Text(".codex/export/export.targets"), calls = File.ReadAllText(Path.Combine(yard.Root, "calls"));
        System.Xml.Linq.XDocument.Parse(targets);
        Check.That(targets.Contains("<FileVersion>2.1.0.0</FileVersion>") && targets.Contains("<Version>2.1.0-beta</Version>") && targets.Contains("<Product>Kite &amp; Co</Product>") && targets.Contains("<Company>A%3BB %24(x)</Company>") && targets.Contains("<OutputType>WinExe</OutputType>"), targets);
        Check.That(calls.Contains("-p:Extra=1%3B2") && calls.TrimEnd().EndsWith("-p:CodexDevLink=false") && calls.Contains("-p:Configuration=Release") && calls.Contains("-p:RuntimeIdentifier=win-x64"), calls);
        Check.That(!Directory.Exists(to + ".codex-part"), "nothing is left of the making");
    }

    [Test]
    public static void NoLicenceIsLost()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        yard.Settings("""{ "Notices": ["Fonts/LICENSE.txt", "Sounds/LICENSE.txt"] }""");
        yard.Write("Game/Fonts/LICENSE.txt", "terms of the fonts"); yard.Write("Game/Sounds/LICENSE.txt", "terms of the sounds");
        var made = yard.Run();
        string index = File.ReadAllText(Path.Combine(made.Folder, "Game/Licenses/THIRD-PARTY.txt"));
        var texts = Directory.GetFiles(Path.Combine(made.Folder, "Game/Licenses"), "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToArray();
        foreach (string text in new[] { "MIT text", "zlib text", "png text", "notices of .NET", "terms of the fonts", "terms of the sounds" }) Check.That(texts.Count(t => t == text) == 1, $"\"{text}\" is there {texts.Count(t => t == text)} times");
        // Each file the index names is there.
        foreach (string line in index.Split("\r\n").Select(l => l.Trim()).Where(l => l.StartsWith("Licenses/") || l.StartsWith("Content/"))) Check.That(File.Exists(Path.Combine(made.Folder, "Game", line)), $"the index names {line}");
        Check.That(index.Contains("Two.Texts 1.2.0") && index.Contains("licence: MIT") && index.Contains("Someone 2020") && index.Contains("https://example.com/two") && index.Contains("Microsoft.NETCore.App.Runtime.win-x64 10.0.0") && index.Contains("Content/Licenses/engine.txt"), index);
        Check.That(!index.Contains("Kite 1.0.0") && !index.Contains("deprecateLicenseUrl"), "a project is no package");
        Check.That(made.Warnings.Any(w => w.Contains("Gone 3.0.0")) && made.Warnings.Any(w => w.Contains("Silent 2.0.0")), "what says nothing is told");
    }

    [Test]
    public static void AFailedExportLeavesTheLast()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        yard.Run();
        string to = Path.Combine(yard.Game, "Export/Kite"), manifest = Path.Combine(to, GameExport.Manifest), was = File.ReadAllText(manifest);
        void Refused(string what, Action wrong, Action right)
        {
            wrong();
            string said = yard.Fails();
            Check.That(said != null && said.Contains(what), $"\"{what}\" is expected, and it says: {said}");
            Check.That(File.ReadAllText(manifest) == was && !Directory.Exists(to + ".codex-part"), what + ": the last export stays, and no part of the new one");
            right();
        }
        void Plain() => yard.Settings("{ }");
        Refused("the publish ended with 3", () => yard.Ends = 3, () => yard.Ends = 0);
        Refused("is a library", () => yard.Output = "Library", () => yard.Output = "WinExe");
        Refused("the publish made no Kite.exe", () => File.Move(yard.Root + "/publish/Kite.exe", yard.Root + "/kept"), () => File.Move(yard.Root + "/kept", yard.Root + "/publish/Kite.exe"));
        Refused("opens a console window", () => yard.Write("publish/Kite.exe", Program(false)), () => yard.Write("publish/Kite.exe", Program(true)));
        Refused("the scene town is not baked", () => yard.Settings("""{ "Exclude": ["Baked/"] }"""), Plain);
        Refused("no content file is Maps/*.bin", () => yard.Settings("""{ "Required": ["Maps/*.bin"] }"""), Plain);
        Refused("it ended with 7", () => yard.Settings("""{ "Before": ["exit 7"] }"""), Plain);
        Refused("cannot be a program's name", () => yard.Settings("""{ "Executable": "a/b" }"""), Plain);
        Refused("is not like 1.2.3", () => yard.Settings("""{ "Version": "two" }"""), Plain);
        Refused("cannot be a folder's name", () => yard.Settings("""{ "Folder": "a/b" }"""), Plain);
        Refused("cannot be a folder's name", () => yard.Settings("""{ "Folder": ".." }"""), Plain);
        Refused("does not say where the file goes", () => yard.Settings("""{ "Sign": "sign it" }"""), Plain);
        Refused("has no signature", () => yard.Settings("""{ "Sign": "echo {file}" }"""), Plain);
        Refused("it ended with 5", () => yard.Settings("""{ "Sign": "exit 5; {file}" }"""), Plain);
        Refused("no notice nothing.txt", () => yard.Settings("""{ "Notices": ["nothing.txt"] }"""), Plain);
        Refused("no icon", () => yard.Settings("""{ "Icon": "none.png" }"""), Plain);
        Refused("holds the project", () => yard.Settings("""{ "Out": ".." }"""), Plain);
        Refused("is in the content folder", () => yard.Settings("""{ "Out": "Content/Game" }"""), Plain);
        Refused("is there and is no export", () => yard.Settings("""{ "Out": "Kite" }"""), Plain);
        Refused("no " + Path.Combine(yard.Game, "Other.csproj"), () => yard.Settings("""{ "Project": "Other.csproj" }"""), Plain);
        yard.Write("Game/Content/Levels/more.bin", "more");
        Check.That(yard.Fails() == null && File.ReadAllText(manifest) != was, "and one that does not fail takes its place");
    }

    /// <summary>A game's build may bake (Tools/GameContent.targets): what goes along is what is there after it.</summary>
    [Test]
    public static void ABakeDuringThePublishCounts()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        yard.During = "rm Content/Baked/Scenes/town/town.bin; echo new > Content/Baked/Scenes/town/other.bin";
        var made = yard.Run();
        Check.That(File.Exists(made.Folder + "/Game/Content/Baked/Scenes/town/other.bin") && !File.Exists(made.Folder + "/Game/Content/Baked/Scenes/town/town.bin"), "the new files of the bake, and not the old");
        // A fresh checkout has no bake before its first build.
        Directory.Delete(yard.Game + "/Content/Baked", true);
        yard.During = "mkdir -p Content/Baked/Scenes/town; echo first > Content/Baked/Scenes/town/town.bin";
        Check.That(File.Exists(yard.Run().Folder + "/Game/Content/Baked/Scenes/town/town.bin"), "the first bake of a checkout");
        yard.During = "rm -r Content/Baked";
        Check.That(yard.Fails()?.Contains("the scene town is not baked") == true, "and what is needed is still asked for");
    }

    [Test]
    public static void AllOfItCanLieBesideTheProgram()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        yard.Settings("""{ "Folder": "" }""");
        var made = yard.Run();
        Check.That(File.Exists(made.Program) && File.Exists(made.Folder + "/native.dll") && File.Exists(made.Folder + "/Content/Meshes/a.brm") && File.Exists(made.Folder + "/Licenses/THIRD-PARTY.txt") && !Directory.Exists(made.Folder + "/Game"), "in one folder");
    }

    /// <summary>The command signs what has no signature, before the manifest is written. (The stand-in only writes the size of one into the head.)</summary>
    [Test]
    public static void WhatHasNoSignatureIsSigned()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        byte[] Signed() { var file = Program(true); file[0x98 + 148] = 8; return file; }
        yard.Write("publish/theirs.dll", Signed());
        yard.Settings("""{ "Sign": "echo \"{file}\" >> ../signed; printf '\\010' | dd of=\"{file}\" bs=1 seek=300 conv=notrunc 2>/dev/null" }""");
        File.Delete(yard.Root + "/publish/codex-bake.dll");
        var made = yard.Run();
        var done = File.ReadAllLines(yard.Root + "/signed").Select(Path.GetFileName).ToArray();
        Check.That(done.SequenceEqual(["native.dll", "Kite.exe"]), "the program and the library that had none: " + string.Join(", ", done));
        Check.That(PortableExecutable.IsSigned(made.Program) && !PortableExecutable.IsSigned(yard.Root + "/publish/Kite.exe") && !PortableExecutable.IsSigned(yard.Root + "/assets.json"), "and it shows");
        Check.That(File.ReadAllText(Path.Combine(made.Folder, GameExport.Manifest)).Contains(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(made.Program))).ToLowerInvariant()), "the manifest is of the signed program");
    }

    [Test]
    public static void TheVcRuntimeCanGoAlong()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        yard.Settings("""{ "VcRuntime": "AppLocal", "VcRuntimeFolder": "../redist" }""");
        yard.Write("redist/vcruntime140.dll", Program(true, ["msvcp140.dll"])); yard.Write("redist/concrt140.dll", Program(true));
        Check.That(yard.Fails()?.Contains("msvcp140.dll") == true, "one that is needed by another and is missing is named");
        yard.Write("redist/msvcp140.dll", Program(true, ["VCRUNTIME140.dll"]));
        var made = yard.Run();
        Check.That(File.Exists(made.Folder + "/Game/vcruntime140.dll") && File.Exists(made.Folder + "/Game/msvcp140.dll") && !File.Exists(made.Folder + "/Game/concrt140.dll"), "those that are needed, and theirs");
        Check.That(!File.ReadAllText(Path.Combine(made.Folder, GameExport.Requirements)).Contains("Visual C++"), "then the PC needs none");
        yard.Settings("""{ "VcRuntime": "AppLocal", "VcRuntimeFolder": "nowhere" }""");
        Check.That(yard.Fails()?.Contains("no folder") == true, "a folder that is not there");
    }

    [Test]
    public static void TheGamesOwnPublishMayBringTheContent()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        yard.Settings("""{ "CopyContent": false, "Scenes": "Own", "ContentFolder": "Data", "Required": ["a.bin"], "Exclude": ["*.raw"], "Console": true }""");
        yard.Write("publish/Data/a.bin", "a"); yard.Write("publish/Data/raw/a.raw", "a"); yard.Write("publish/Kite.exe", Program(false));
        var made = yard.Run();
        Check.That(File.Exists(made.Folder + "/Game/Data/a.bin") && !Directory.Exists(made.Folder + "/Game/Data/raw") && !File.Exists(made.Folder + "/Game/Content/Meshes/a.brm"), "its rules are applied, and nothing is copied");
        yard.Settings("""{ "Scenes": "Source", "Console": true }""");
        Check.That(File.Exists(yard.Run().Folder + "/Game/Content/Scenes/town/scene.json"), "a game that reads its scenes gets them");
    }

    [Test]
    public static void TheCommandSaysHowItWent()
    {
        if (!CanRun) return;
        using var yard = new Yard();
        var (o, e) = (Console.Out, Console.Error);
        var said = new StringWriter();
        Console.SetOut(TextWriter.Synchronized(said)); Console.SetError(TextWriter.Synchronized(said));
        try
        {
            string to = Path.Combine(yard.Root, "elsewhere");
            Check.That(yard.Command("--export", "--out", to, "--version", "3.4", "--config", "Test", "--zip", "--symbols", "--vc-runtime", "require") == 0 && File.Exists(to + "/Kite.exe") && File.Exists(to + "-symbols/Kite.pdb") && File.Exists(yard.Root + "/Kite-3.4-win-x64.zip"), "made as the words say: " + said);
            Check.That(File.ReadAllText(yard.Root + "/calls").Contains("-p:Configuration=Test"), "with their configuration");
            Check.That(yard.Command("--console") == 0 && yard.Text(".codex/export/export.targets").Contains("<OutputType>Exe<"), "with its console");
            Check.That(yard.Command("--version", "x") == 1 && yard.Command("--what") == 2 && yard.Command("--vc-runtime", "maybe") == 2 && ExportCommand.Run(["--out"]) == 2 && ExportCommand.Run(["--help"]) == 0, "0, 1 and 2");
            Check.That(ExportCommand.Run(["--project", yard.Root + "/none"]) == 1, "a project that is not there");
        }
        finally { Console.SetOut(o); Console.SetError(e); }
    }
}
