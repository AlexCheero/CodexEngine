using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using CodexEngine.Export;

namespace CodexEngine.Tests;

/// <summary>Exports for Linux, macOS, Android and iOS, with the stand-in for dotnet of <see cref="ExportGameTests"/>. Nothing is built.</summary>
static class ExportPlatformTests
{
    static byte[] Picture(int side) => ExportTests.PngImage(side, Enumerable.Range(0, side * side * 4).Select(i => (byte)(i % 4 == 0 ? 200 : i % 4 == 3 ? 255 : 0)).ToArray());

    /// <summary>A library of Linux, by its first bytes, its processor and the glibc it names.</summary>
    static byte[] Elf(ushort machine, string more = "")
    {
        var file = new byte[64 + more.Length];
        "\x7f"u8.CopyTo(file); "ELF"u8.CopyTo(file.AsSpan(1));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(18), machine);
        Encoding.ASCII.GetBytes(more).CopyTo(file, 64);
        return file;
    }

    /// <summary>A library of macOS with its one command: the oldest system it runs on.</summary>
    static byte[] MachO(int major, int minor, bool old = false)
    {
        var file = new byte[64];
        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
        Put(0, 0xFEEDFACF); Put(4, 0x0100000C); Put(16, 1);
        Put(32, old ? 0x24u : 0x32u); Put(36, 24);
        if (old) Put(40, (uint)(major << 16 | minor << 8)); else { Put(40, 1); Put(44, (uint)(major << 16 | minor << 8)); }
        return file;
    }

    /// <summary>What the stand-in's publish makes for a system that is not Windows.</summary>
    static ExportGameTests.Yard Yard()
    {
        var yard = new ExportGameTests.Yard();
        File.Delete(yard.Root + "/publish/Kite.exe"); File.Delete(yard.Root + "/publish/native.dll");
        yard.Write("publish/Kite", Elf(62)); yard.Write("publish/Kite.dll", "the game"); yard.Write("publish/createdump", "a tool");
        yard.Write("Game/icon.png", Picture(256));
        return yard;
    }

    static Dictionary<string, UnixFileMode> Packed(string archive)
    {
        using var tar = new TarReader(new GZipStream(File.OpenRead(archive), CompressionMode.Decompress));
        var files = new Dictionary<string, UnixFileMode>();
        while (tar.GetNextEntry() is { } entry) files.Add(entry.Name, entry.Mode);
        return files;
    }

    const UnixFileMode Runs = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    [Test]
    public static void NativeFilesSayTheirSystem()
    {
        Check.That(NativeFiles.Glibc(Elf(62, "GLIBC_2.2.5\0GLIBC_2.34\0GLIBC_2.9\0GLIBC_PRIVATE\0")) == new Version(2, 34) && NativeFiles.Glibc(Elf(62)) == null && NativeFiles.Glibc("GLIBC_2.34"u8.ToArray()) == null, "the newest glibc a library names");
        Check.That(NativeFiles.MacOS(MachO(15, 2)) == new Version(15, 2) && NativeFiles.MacOS(MachO(11, 0, old: true)) == new Version(11, 0) && NativeFiles.MacOS([1, 2, 3]) == null, "the oldest macOS");
        // One file for two processors: an entry for Intel's, whose part is not looked at, and one for Apple's.
        var both = new byte[256];
        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(both.AsSpan(at), value);
        Put(0, 0xCAFEBABE); Put(4, 2); Put(8, 0x01000007); Put(16, 64); Put(20, 64); Put(28, 0x0100000C); Put(36, 128); Put(40, 64);
        MachO(12, 0).CopyTo(both, 64); MachO(14, 0).CopyTo(both, 128);
        Check.That(NativeFiles.MacOS(both) == new Version(14, 0), "that of Apple's processors: " + NativeFiles.MacOS(both));
        var random = new Random(5);
        foreach (var good in new[] { both, MachO(15, 0) })
            for (int i = 0; i < 4000; i++)
            {
                var bad = (byte[])good.Clone();
                for (int k = random.Next(1, 5); k > 0; k--) bad[random.Next(4, bad.Length)] = (byte)random.Next(256);
                NativeFiles.MacOS(bad[..random.Next(bad.Length)]);
            }
    }

    [Test]
    public static void SettingsOfPlatformsAreRead()
    {
        var said = ExportTests.Settings("""{ "Name": "Kite", "Export": { "Platform": "Android", "BuildNumber": 7, "MacOS": { "MinimumVersion": "15.0" }, "Android": { "Natives": "Phone", "Orientation": "Any", "Properties": { "AnyName": "1" } }, "IOS": null } }""");
        Check.That(said.Platform == ExportPlatform.Android && said.BuildNumber == 7 && said.MacOS.MinimumVersion == "15.0" && said.Android.Natives == "Phone" && said.Android.Orientation == ExportOrientation.Any && said.Android.MinimumApi == 33 && said.IOS.MinimumVersion == "16.0", "each has its part");
        Check.That(ExportTests.Settings("""{ "Name": "Kite" }""").Platform == ExportPlatform.Windows, "Windows when nothing is said");
        Check.That(ExportTests.Refused("""{ "Name": "Kite", "Export": { "Android": { "Keystor": "a" } } }""") && ExportTests.Refused("""{ "Name": "Kite", "Export": { "IOS": { "Keystore": "a" } } }"""), "a misspelt key of a part is refused, and one of another's");
        Check.That(ExportPlatforms.TryParse("MacOS", out var mac) && mac == ExportPlatform.MacOS && !ExportPlatforms.TryParse("1", out _) && !ExportPlatforms.TryParse("", out _) && !ExportPlatforms.TryParse("dos", out _), "words, not numbers");
        Check.That(ExportPlatforms.All.All(p => ExportPlatforms.TryParse(p.Word(), out var same) && same == p) && ExportPlatforms.All.Select(p => p.Runtime()).Distinct().Count() == 5, "each has a word and a name of .NET's");
    }

    [Test]
    public static void APictureBecomesTheIconsOfApple()
    {
        byte[] icns = IconFile.ToIcns(Picture(64));
        Check.That(icns.AsSpan(0, 4).SequenceEqual("icns"u8) && BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(4)) == icns.Length, "its head");
        var names = new List<string>();
        int at = 8;
        for (; at < icns.Length; at += BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(at + 4)))
        {
            names.Add(Encoding.ASCII.GetString(icns, at, 4));
            Check.That(icns[at + 8] == 0x89 && icns.AsSpan(at + 9, 3).SequenceEqual("PNG"u8), "a PNG");
        }
        Check.That(at == icns.Length && names.SequenceEqual(["icp4", "icp5", "ic11", "ic12"]), "the sizes up to the picture's own: " + string.Join(" ", names));
        // Clear glass becomes white for the store, and stays clear elsewhere.
        byte[] clear = ExportTests.PngImage(16, new byte[16 * 16 * 4]);
        Check.That(IconFile.Sized(clear, 4, opaque: true).AsSpan(16, 8).SequenceEqual((byte[])[0, 0, 0, 4, 0, 0, 0, 4]) && !IconFile.Sized(clear, 4, opaque: true).SequenceEqual(IconFile.Sized(clear, 4)), "of the size asked for, and not to be seen through");
    }

    [Test]
    public static void AnExportForLinux()
    {
        if (!ExportGameTests.CanRun) return;
        using var yard = Yard();
        yard.Settings("""{ "Platform": "Linux", "Zip": true, "Icon": "icon.png", "Version": "1.2" }""");
        yard.Write("publish/libjolt.so", Elf(62, "GLIBC_2.31\0GLIBC_2.35\0"));
        var made = yard.Run();
        string to = Path.Combine(yard.Game, "Export/Kite-linux");
        Check.That(made.Folder == to && made.Program == to + "/Kite" && File.Exists(to + "/Game/Content/Meshes/a.brm") && File.Exists(to + "/Kite.png") && !File.Exists(to + "/Game/Kite") && !File.Exists(to + "/Game/createdump"), "the game in a folder of its own");
        string needs = File.ReadAllText(Path.Combine(to, GameExport.Requirements));
        Check.That(needs.Contains("glibc 2.35 or later") && !needs.Contains('\r') && !needs.Contains("Visual C++"), needs);
        Check.That(File.ReadAllText(yard.Root + "/calls").Contains("-p:RuntimeIdentifier=linux-x64"), "published for it");
        var files = Packed(made.Archive);
        Check.That(Path.GetFileName(made.Archive) == "Kite-1.2-linux-x64.tar.gz" && files.Count == made.Files + 1 && files.Keys.All(f => f.StartsWith("Kite-linux/")), "packed in one folder: " + made.Archive);
        Check.That((files["Kite-linux/Kite"] & Runs) == Runs && (files["Kite-linux/Game/libjolt.so"] & Runs) == Runs && (files["Kite-linux/Game/Kite.dll"] & Runs) == 0, "what may be started is marked so");
    }

    [Test]
    public static void AnExportForMacOS()
    {
        if (!ExportGameTests.CanRun || OperatingSystem.IsMacOS()) return;   // (there it is signed for real, and these are no programs)
        using var yard = Yard();
        yard.Settings("""{ "Platform": "MacOS", "Zip": true, "Icon": "icon.png", "Version": "1.2.3-beta", "Company": "Paper & Sons", "BuildNumber": 4 }""");
        yard.Write("publish/libMoltenVK.dylib", MachO(11, 0)); yard.Write("publish/libjolt.dylib", MachO(15, 0));
        var made = yard.Run();
        string to = Path.Combine(yard.Game, "Export/Kite-macos"), contents = to + "/Kite.app/Contents";
        Check.That(made.Program == contents + "/MacOS/Kite" && !Directory.Exists(to + "/Game") && File.ReadAllText(made.Program) == "host\n" && (File.GetUnixFileMode(made.Program) & Runs) == Runs, "the program, made to look into Resources");
        Check.That(Directory.GetFileSystemEntries(contents + "/MacOS").Length == 1 && !File.Exists(contents + "/Resources/Kite") && File.Exists(contents + "/Resources/Kite.dll") && File.Exists(contents + "/Resources/Content/Meshes/a.brm"), "all else is under Resources");
        Check.That(File.Exists(contents + "/Resources/libvulkan.1.dylib") && !File.Exists(contents + "/Resources/libMoltenVK.dylib"), "MoltenVK under the name that is looked for");
        var plist = XDocument.Parse(File.ReadAllText(contents + "/Info.plist")).Root.Element("dict").Elements().ToArray();
        string Said(string key) { int i = Array.FindIndex(plist, e => e.Value == key); return i < 0 ? null : plist[i + 1].Value; }
        Check.That(Said("CFBundleIdentifier") == "game.papersons.kiteco" && Said("CFBundleName") == "Kite & Co" && Said("CFBundleShortVersionString") == "1.2.3" && Said("CFBundleVersion") == "4" && Said("CFBundleExecutable") == "Kite" && Said("LSMinimumSystemVersion") == "15.0", "what Finder reads");
        Check.That(File.ReadAllBytes(Path.Combine(contents, "Resources", Said("CFBundleIconFile"))).AsSpan(0, 4).SequenceEqual("icns"u8), "its icon");
        Check.That(File.ReadAllText(Path.Combine(to, GameExport.Requirements)).Contains("macOS 15.0 or later") && made.Warnings.Any(w => w.Contains("not signed")), "what it needs, and what is left to do");
        string targets = yard.Text(".codex/export/export.targets");
        XDocument.Parse(targets);
        Check.That(targets.Contains("../Resources/$(AssemblyName)") && targets.Contains("Silk.NET.MoltenVK.Native"), targets);
        var files = Packed(made.Archive);
        Check.That((files["Kite-macos/Kite.app/Contents/Resources/libjolt.dylib"] & Runs) == Runs && files.Count == made.Files + 1, "the .app packed");
        void Refused(string what, string export) { yard.Settings(export); string said = yard.Fails(); Check.That(said?.Contains(what) == true, $"\"{what}\" is expected, and it says: {said}"); }
        Refused("is no identifier", """{ "Platform": "MacOS", "Identifier": "kite" }""");
        Refused("not like 15.0", """{ "Platform": "MacOS", "MacOS": { "MinimumVersion": "new" } }""");
        File.Delete(yard.Root + "/publish/libMoltenVK.dylib");
        Refused("no libMoltenVK.dylib", """{ "Platform": "MacOS" }""");
    }

    /// <summary>The real bindings beside the game: what they call and where they look for Vulkan is read from them.</summary>
    static void Bindings(ExportGameTests.Yard yard)
    {
        foreach (var type in new[] { typeof(Brutal.VulkanApi.Vulkan), typeof(Brutal.VulkanApi.Vma.VmaAllocator) })
            yard.Write("publish/" + Path.GetFileName(type.Assembly.Location), File.ReadAllBytes(type.Assembly.Location));
    }

    [Test]
    public static void TheBindingsFindVulkanOnAPhone()
    {
        string own = typeof(Brutal.VulkanApi.Vulkan).Assembly.Location;
        RenderingTextureTests.InFolder(folder =>
        {
            string copy = Path.Combine(folder, "Brutal.Vulkan.dll");
            File.Copy(own, copy);
            Check.That(PortableExecutable.FindVulkanOnPhones(copy), "its question is found");
            byte[] was = File.ReadAllBytes(own), now = File.ReadAllBytes(copy);
            int[] changed = Enumerable.Range(0, was.Length).Where(i => was[i] != now[i]).ToArray();
            Check.That(was.Length == now.Length && changed.Length is > 0 and <= 5 && changed[^1] - changed[0] < 5, "one call is changed, and nothing else");
            Check.That(PortableExecutable.FindVulkanOnPhones(copy) && File.ReadAllBytes(copy).SequenceEqual(now), "once is enough");
            // It still loads, and finds the library of this system.
            if (!OperatingSystem.IsLinux() || !System.Runtime.InteropServices.NativeLibrary.TryLoad("libvulkan.so.1", out _)) return;
            var context = new System.Runtime.Loader.AssemblyLoadContext("patched", isCollectible: false);
            try { System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(context.LoadFromAssemblyPath(copy).GetType("Brutal.VulkanApi.Vulkan").TypeHandle); }
            catch (TypeInitializationException e) { Check.That(false, "the changed assembly does not start: " + e.InnerException); }
        });
        Check.That(!PortableExecutable.FindVulkanOnPhones(typeof(ExportPlatformTests).Assembly.Location), "an assembly without the question is told");
        Check.That(PortableExecutable.Calls(typeof(Brutal.VulkanApi.Vma.VmaAllocator).Assembly.Location).Keys.Contains("vma"), "the libraries an assembly calls: " + string.Join(" ", PortableExecutable.Calls(typeof(Brutal.VulkanApi.Vma.VmaAllocator).Assembly.Location).Keys));
    }

    /// <summary>Tools/Native checks what it builds for phones against these lists.</summary>
    [Test]
    public static void TheListsOfNativeFunctionsAreTheBindings()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "CodexEngine.sln"))) root = Path.GetDirectoryName(root);
        foreach (var (library, assembly) in new[] { ("vma", "Brutal.Vulkan.Vma.dll"), ("stb", "Brutal.Stb.dll") })
        {
            var calls = PortableExecutable.Calls(Path.Combine(AppContext.BaseDirectory, assembly))[library];
            var listed = File.ReadAllLines(Path.Combine(root, "Tools", "Native", library + ".functions.txt"));
            Check.That(listed.Order(StringComparer.Ordinal).SequenceEqual(calls.Order(StringComparer.Ordinal)), $"{library}.functions.txt is not what {assembly} calls: " + string.Join(" ", calls.Except(listed).Concat(listed.Except(calls))));
        }
    }

    [Test]
    public static void AnAppForAndroid()
    {
        if (!ExportGameTests.CanRun) return;
        using var yard = Yard();
        Bindings(yard);
        void Settings(string more) => yard.Settings("""{ "Platform": "Android", "Icon": "icon.png", "Version": "1.2", "BuildNumber": 9, "Identifier": "com.paper.kite" """ + more + " }");
        void Refused(string what, string more) { Settings(more); string said = yard.Fails(); Check.That(said?.Contains(what) == true, $"\"{what}\" is expected, and it says: {said}"); }

        // Without the library no package has.
        Refused("libvma.so for android-arm64 is in no package", "");
        Refused("no folder", """, "Android": { "Natives": "Phone" }""");
        yard.Write("Game/Phone/libvma.so", Elf(62));
        Refused("no library for 64-bit ARM", """, "Android": { "Natives": "Phone" }""");
        yard.Write("Game/Phone/libvma.so", Elf(183));
        Refused("no keystore", """, "Android": { "Natives": "Phone", "Keystore": "key.jks", "KeyAlias": "a" }""");
        Refused("is no identifier", """, "Android": { "Natives": "Phone", "Identifier": "com.paper-sons.kite" }""");
        yard.Settings("""{ "Platform": "Android" }""");
        Check.That(yard.Fails()?.Contains("\"Identifier\"") == true, "a name among all apps is needed");

        Settings(""", "Android": { "Natives": "Phone", "Properties": { "AndroidSdkDirectory": "/sdk" } }""");
        var made = yard.Run();
        string to = Path.Combine(yard.Game, "Export/Kite-android");
        Check.That(made.Program == to + "/Kite-1.2.apk" && File.ReadAllText(made.Program) == "game-Signed.apk\n" && File.Exists(to + "/Kite-1.2.aab") && !Directory.Exists(to + "/Content"), "the signed packages alone");
        Check.That(made.Warnings.Any(w => w.Contains("debug key")), "for no store");
        string shell = Path.Combine(yard.Game, ".codex/export/android");
        Check.That(Directory.GetFiles(shell + "/managed").Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(["Brutal.Vulkan.Vma.dll", "Brutal.Vulkan.dll", "Kite.dll"]) && File.Exists(shell + "/natives/arm64-v8a/libvma.so"), "the game's assemblies and libraries");
        var app = XDocument.Parse(File.ReadAllText(shell + "/Kite.csproj"));
        string Said(string name) => app.Descendants(name).SingleOrDefault()?.Value;
        Check.That(Said("TargetFramework") == "net10.0-android" && Said("RuntimeIdentifier") == "android-arm64" && Said("ApplicationId") == "com.paper.kite" && Said("ApplicationVersion") == "9" && Said("ApplicationTitle") == "Kite & Co" && Said("SupportedOSPlatformVersion") == "33" && Said("AndroidSdkDirectory") == "/sdk", app.ToString());
        XNamespace android = "http://schemas.android.com/apk/res/android";
        var manifest = XDocument.Parse(File.ReadAllText(shell + "/AndroidManifest.xml"));
        Check.That(manifest.Descendants("application").Single().Attribute(android + "icon")?.Value == "@mipmap/ic_launcher" && !manifest.Descendants("uses-permission").Any() && File.Exists(shell + "/Resources/mipmap-xxhdpi/ic_launcher.png"), "the icon, and no rights it needs not");
        var activity = manifest.Descendants("activity").Single();
        Check.That(activity.Attribute(android + "screenOrientation")?.Value == "sensorLandscape" && activity.Attribute(android + "label")?.Value == "Kite & Co"
            && new[] { "locale", "fontScale", "colorMode", "assetsPaths" }.All(activity.Attribute(android + "configChanges").Value.Split('|').Contains), "a setting changed while the game runs does not end it");
        string start = File.ReadAllText(shell + "/Start.cs");
        Check.That(start.Contains($"Register(\"{activity.Attribute(android + "name").Value}\")"), "the activity is the one of the manifest");
        Check.That(start.Contains("new AssemblyName(\"Kite\")") && !new[] { "@Assembly", "@Orientations" }.Any(start.Contains), "the start of this game");
        using (var tar = new TarReader(File.OpenRead(shell + "/Assets/game.tar")))
        {
            var names = new List<string>();
            while (tar.GetNextEntry() is { } entry) names.Add(entry.Name);
            Check.That(names.Contains("Content/Meshes/a.brm") && names.Contains("Licenses/THIRD-PARTY.txt") && !names.Any(n => n.EndsWith(".dll") || n.EndsWith(".deps.json")), "the content in one file: " + string.Join(" ", names));
        }
        string calls = File.ReadAllText(yard.Root + "/calls");
        Check.That(calls.Contains("-p:UseAppHost=false") && calls.Contains("-p:SelfContained=false") && !calls.Contains("AndroidKeyStore"), "assemblies for any system");

        // With a key of its own: its password never is on a command line.
        yard.Write("Game/key.jks", "a key");
        Refused(AndroidExportSettings.StorePassword, """, "Android": { "Natives": "Phone", "Keystore": "key.jks", "KeyAlias": "mine" }""");
        Environment.SetEnvironmentVariable(AndroidExportSettings.StorePassword, "open sesame");
        try { made = yard.Run(); }
        finally { Environment.SetEnvironmentVariable(AndroidExportSettings.StorePassword, null); }
        calls = File.ReadAllText(yard.Root + "/calls");
        Check.That(calls.Contains("-p:AndroidSigningKeyAlias=mine") && calls.Contains("env:" + AndroidExportSettings.StorePassword) && !calls.Contains("sesame") && !made.Warnings.Any(w => w.Contains("debug key")), "signed with it");
    }

    [Test]
    public static void AnAppForIOS()
    {
        if (!ExportGameTests.CanRun) return;
        using var yard = Yard();
        Bindings(yard);
        const string plain = """{ "Icon": "icon.png", "Version": "1.2-rc", "Identifier": "com.paper-sons.kite", "IOS": { "Orientation": "Portrait" }""";
        yard.Settings(plain + """, "Platform": "IOS" }""");
        if (!OperatingSystem.IsMacOS()) Check.That(yard.Fails()?.Contains("on a Mac") == true, "the app itself is made there");
        yard.Settings(plain + """, "Platform": "IOS", "ProjectOnly": true }""");
        var made = yard.Run();
        string to = Path.Combine(yard.Game, "Export/Kite-ios");
        Check.That(made.Program == to + "/Kite.csproj" && made.Warnings.Any(w => w.Contains("libvma.a")), "its project is made anywhere, and says what it is without");
        var app = XDocument.Parse(File.ReadAllText(made.Program));
        Check.That(app.Descendants("TargetFramework").Single().Value == "net10.0-ios" && app.Descendants("ApplicationDisplayVersion").Single().Value == "1.2" && app.Descendants("NativeReference").Count() == 4, app.ToString());
        Check.That(File.Exists(to + "/bundle/Content/Meshes/a.brm") && File.Exists(to + "/managed/Kite.dll") && File.Exists(to + "/Assets.xcassets/AppIcon.appiconset/icon.png"), "all it is built of");
        string plist = File.ReadAllText(to + "/Info.plist");
        XDocument.Parse(plist);
        Check.That(plist.Contains("<string>UIInterfaceOrientationPortrait</string></array>") && !plist.Contains("Landscape") && File.ReadAllText(to + "/Start.cs").Contains("\"Portrait\""), "held upright");
        JsonDocument.Parse(File.ReadAllText(to + "/Assets.xcassets/AppIcon.appiconset/Contents.json")).Dispose();
    }

    [Test]
    public static void TheCommandTakesSeveralPlatforms()
    {
        if (!ExportGameTests.CanRun || OperatingSystem.IsMacOS()) return;
        using var yard = Yard();
        yard.Write("publish/libMoltenVK.dylib", MachO(11, 0));
        yard.Settings("""{ "Out": "Made", "Identifier": "com.paper.kite" }""");
        var (o, e) = (Console.Out, Console.Error);
        var said = new StringWriter();
        Console.SetOut(TextWriter.Synchronized(said)); Console.SetError(TextWriter.Synchronized(said));
        try
        {
            Check.That(yard.Command("--platform", "linux,macos") == 0 && yard.Has("Made-linux/Kite") && yard.Has("Made-macos/Kite.app/Contents/Info.plist") && !Directory.Exists(yard.Game + "/Made"), "each beside the place of the file's own: " + said);
            string to = Path.Combine(yard.Root, "elsewhere");
            Check.That(yard.Command("--platform", "linux", "--out", to) == 0 && File.Exists(to + "/Kite"), "one goes where the line says");
            Check.That(yard.Command("--platform", "ios", "--project-only", "--build-number", "12", "--out", to + "/ios") == 0 && File.ReadAllText(to + "/ios/Kite.csproj").Contains("<ApplicationVersion>12<"), "a project of an app: " + said);
            Check.That(yard.Command("--platform", "dos") == 2 && yard.Command("--platform", "linux,") == 2 && yard.Command("--build-number", "0") == 2, "what is no platform or number");
        }
        finally { Console.SetOut(o); Console.SetError(e); }
    }
}
