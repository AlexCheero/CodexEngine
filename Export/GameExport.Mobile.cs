using System.Diagnostics;
using System.Formats.Tar;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexEngine.Export;

// Phones start no program of their own making: they start an app. So the game is published as assemblies for no system in particular, and a small
// project is written around them (Shell/): it references them, brings the native libraries and the content, and calls the game's Main where SDL wants it.
// Building that project is the platform's own SDK's work. Both platforms go the same way and differ in that project alone.
public sealed partial class GameExport
{
    // The builds of SDL and OpenAL Soft for phones: BRUTAL has them for PCs only.
    const string SdlPackage = "ppy.SDL3-CS", SdlVersion = "2026.1217.0", OpenAlPackage = "MonoGame.Library.OpenAL", OpenAlVersion = "1.25.2.2";
    /// <summary>The native libraries of BRUTAL's bindings an app has from those packages, from MoltenVK or from the phone.</summary>
    static readonly string[] Brought = ["SDL3", "openal", "vulkan"];

    bool IsAndroid => Platform == ExportPlatform.Android;
    MobileExportSettings Phone => IsAndroid ? settings.Android : settings.IOS;
    string PhoneIdentifier => Phone.Identifier ?? settings.Identifier;

    /// <summary>What can be known to fail before minutes of building.</summary>
    void CheckMobile()
    {
        if (PhoneIdentifier == null) throw new InvalidDataException("an app needs a name among all apps: \"Export\": { \"Identifier\": \"com.company.game\" }. A store never lets it change");
        CheckIdentifier(PhoneIdentifier, IsAndroid ? "_" : "-");
        if (settings.Icon != null && !settings.Icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("the icon of an app is made of a .png, and \"Icon\" names none");
        if (Phone.Natives != null && !Directory.Exists(NativesFolder())) throw new InvalidDataException($"no folder {NativesFolder()}, which \"Natives\" names");
        if (settings.ProjectOnly) return;
        if (!IsAndroid && !OperatingSystem.IsMacOS()) throw new InvalidDataException("an app for iOS is built by Xcode, on a Mac: export there, or write its project here with --project-only and build that on a Mac");
        if (!IsAndroid || settings.Android.Keystore == null) return;
        if (!File.Exists(KeystorePath())) throw new InvalidDataException($"no keystore {KeystorePath()}");
        if (settings.Android.KeyAlias == null) throw new InvalidDataException("\"Keystore\" needs \"KeyAlias\", the name of the key in it");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AndroidExportSettings.StorePassword))) throw new InvalidDataException($"the keystore's password is not in the environment as {AndroidExportSettings.StorePassword}");
    }

    /// <summary>In the app's project. The SDK of Android takes every .so below the project along, and tells its processor by its folder.</summary>
    string NativesPlace => IsAndroid ? "natives/arm64-v8a" : "natives";
    string NativesFolder() => Path.GetFullPath(Path.Combine(project.Root, Phone.Natives));
    string KeystorePath() => Path.GetFullPath(Path.Combine(project.Root, settings.Android.Keystore));

    ExportResult Mobile(string program, string executable, string assembly, string version, string to, string part, string work, List<string> content, Stopwatch clock)
    {
        string files = Fresh(Path.Combine(work, "managed")), shell = settings.ProjectOnly ? part : Fresh(Path.Combine(work, Platform.Word()));
        Directory.CreateDirectory(shell);
        Publish(program, version, files, work);
        Tidy(files, files, executable, assembly, out var symbols);
        Fill(files, content);
        if (!File.Exists(Path.Combine(files, assembly + ".dll"))) throw new InvalidDataException($"the publish made no {assembly}.dll: does the project publish a single file, or compile ahead of time?");
        Check(files, null);

        MoveAssemblies(files, Path.Combine(shell, "managed"));
        GatherNatives(files, Path.Combine(shell, "managed"), Path.Combine(shell, NativesPlace));
        string app = Path.Combine(shell, executable + ".csproj");
        WriteShell(shell, app, executable, assembly, version);
        List<(string, string)> packages = [(SdlPackage, SdlVersion), (OpenAlPackage, OpenAlVersion)];
        if (!IsAndroid) packages.Add((MoltenVk, MoltenVkVersion));
        if (!settings.ProjectOnly)
        {
            // (first, so that the licences of what it brings are there to be gathered)
            Build(["restore", app]);
            packages.AddRange(Restored(Path.Combine(shell, "obj", "project.assets.json")));
        }
        Notices(files, null, packages.Distinct());
        PackBundle(files, shell);
        if (settings.ProjectOnly)
        {
            WriteAppRequirements(shell, executable);
            log($"build it with: dotnet publish {executable}.csproj -c Release");
            return Finish(part, to, executable, version, executable + ".csproj", symbols, clock);
        }

        List<string> with = ["publish", app, "-c", "Release", "--nologo", "-v", "minimal", "-nodeReuse:false"];
        if (IsAndroid && settings.Android.Keystore != null)
        {
            bool own = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AndroidExportSettings.KeyPassword));
            with.AddRange(["-p:AndroidKeyStore=true", "-p:AndroidSigningKeyStore=" + KeystorePath(), "-p:AndroidSigningKeyAlias=" + settings.Android.KeyAlias,
                "-p:AndroidSigningStorePass=env:" + AndroidExportSettings.StorePassword, "-p:AndroidSigningKeyPass=env:" + (own ? AndroidExportSettings.KeyPassword : AndroidExportSettings.StorePassword)]);
        }
        else if (IsAndroid) Warn("the app is signed with the debug key: phones take it by hand, stores do not. \"Android\": { \"Keystore\", \"KeyAlias\" } names yours");
        Build([.. with]);

        Directory.CreateDirectory(part);
        string first = null;
        foreach (string ending in IsAndroid ? new[] { ".apk", ".aab" } : [".ipa"])
        {
            // (beside the signed one lies one that is not)
            var made = Directory.GetFiles(Path.Combine(shell, "bin"), "*" + ending, SearchOption.AllDirectories).OrderByDescending(f => f.EndsWith("-Signed" + ending, StringComparison.OrdinalIgnoreCase)).ThenByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                ?? throw new InvalidDataException($"the build of the app made no {ending}");
            string name = $"{executable}-{version}{ending}";
            File.Copy(made, Path.Combine(part, name));
            first ??= name;
        }
        WriteAppRequirements(part, executable);
        return Finish(part, to, executable, version, first, symbols, clock);

        void Build(string[] args)
        {
            if (Run(new ProcessStartInfo(dotnet, args) { WorkingDirectory = shell }, log) is not 0 and var code)
                throw new InvalidDataException($"the build of the app ended with {code} ({args[0]}). It needs .NET's {(IsAndroid ? "workload (dotnet workload install android), Android's SDK (ANDROID_HOME) and a JDK (JAVA_HOME)" : "workload (dotnet workload install ios) and Xcode")}: Docs/Export.md, \"Phones\"");
        }
    }

    static string Fresh(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        return folder;
    }

    /// <summary>The game's assemblies go where the app's project finds them; what is left in the folder is what they read.</summary>
    void MoveAssemblies(string files, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string dll in Directory.GetFiles(files, "*.dll")) File.Move(dll, Path.Combine(to, Path.GetFileName(dll)));
        var texts = Directory.GetFiles(files, "*.resources.dll", SearchOption.AllDirectories);
        foreach (string dll in texts) File.Delete(dll);
        if (texts.Length > 0) Warn($"{texts.Length} assemblies with translations are left out: an app has only the texts of the content");
        string vulkan = Path.Combine(to, "Brutal.Vulkan.dll");
        if (File.Exists(vulkan) && !PortableExecutable.FindVulkanOnPhones(vulkan)) throw new InvalidDataException("this version of Brutal.Vulkan looks for Vulkan in a way the export does not know (PortableExecutable.FindVulkanOnPhones), and it would find none on a phone");
    }

    /// <summary>The native libraries for the phone: those the game's packages have for it, then those of the folder <c>Natives</c>.</summary>
    void GatherNatives(string files, string managed, string to)
    {
        Directory.CreateDirectory(to);
        string ending = IsAndroid ? ".so" : ".a", system = IsAndroid ? "android" : "ios";
        foreach (string from in new[] { Path.Combine(files, "runtimes", system, "native"), Path.Combine(files, "runtimes", Runtime, "native"), Phone.Natives == null ? null : NativesFolder() })
            if (from != null && Directory.Exists(from))
                foreach (string file in Directory.GetFiles(from, "*" + ending))
                {
                    // (e_machine: 183 is 64-bit ARM)
                    byte[] head = new byte[20];
                    using (var read = File.OpenRead(file)) read.ReadAtLeast(head, 20, throwOnEndOfStream: false);
                    if (IsAndroid && (!head.AsSpan().StartsWith("\x7f"u8 + "ELF"u8) || BitConverter.ToUInt16(head, 18) != 183)) throw new InvalidDataException($"{file} is no library for 64-bit ARM");
                    File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
                }
        if (Directory.Exists(Path.Combine(files, "runtimes"))) Directory.Delete(Path.Combine(files, "runtimes"), true);

        var missing = Directory.GetFiles(managed, "Brutal.*.dll").SelectMany(dll => PortableExecutable.Calls(dll).Keys).Distinct().Except(Brought).Select(n => $"lib{n}{ending}")
            .Where(n => !File.Exists(Path.Combine(to, n))).Order(StringComparer.Ordinal).ToArray();
        if (missing.Length == 0) return;
        string what = $"{string.Join(", ", missing)} for {Runtime} {(missing.Length == 1 ? "is" : "are")} in no package: build {(missing.Length == 1 ? "it" : "them")} and name the folder with \"{(IsAndroid ? "Android" : "IOS")}\": {{ \"Natives\" }} (Docs/Export.md, \"Native libraries for phones\")";
        // (a project to be built later can be given them later)
        if (settings.ProjectOnly) Warn(what + ", or put them into the project's folder " + NativesPlace); else throw new InvalidDataException(what);
    }

    /// <summary>What the restore of the app's project brought: the licences of these go along too.</summary>
    static IEnumerable<(string, string)> Restored(string assets)
    {
        if (!File.Exists(assets)) return [];
        using var document = JsonDocument.Parse(File.ReadAllBytes(assets));
        var found = new List<(string, string)>();
        if (document.RootElement.TryGetProperty("libraries", out var libraries))
            foreach (var library in libraries.EnumerateObject())
                if (library.Name.Split('/') is [var id, var version] && library.Value.TryGetProperty("type", out var type) && type.GetString() == "package") found.Add((id, version));
        return found;
    }

    /// <summary>Puts the content, the licences and what else lay beside the assemblies into the app: on Android in one file, as an app's files are no files there until it writes them.</summary>
    void PackBundle(string files, string shell)
    {
        foreach (string file in Directory.GetFiles(files))
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) File.Delete(file);
        string bundle = Path.Combine(shell, "bundle");
        if (!IsAndroid) { Directory.Move(files, bundle); return; }
        string assets = Path.Combine(shell, "Assets");
        Directory.CreateDirectory(assets);
        string packed = Path.Combine(assets, "game.tar");
        using (var tar = new TarWriter(File.Create(packed), TarEntryFormat.Pax))
            foreach (string file in Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)) tar.WriteEntry(file, Path.GetRelativePath(files, file).Replace('\\', '/'));
        using var read = File.OpenRead(packed);
        File.WriteAllText(Path.Combine(assets, "game.stamp"), Convert.ToHexString(SHA256.HashData(read)));
        Directory.Delete(files, true);
    }

    static string Source(string name)
    {
        using var stream = new StreamReader(typeof(GameExport).Assembly.GetManifestResourceStream("Shell." + name));
        return stream.ReadToEnd();
    }

    void WriteShell(string shell, string app, string executable, string assembly, string version)
    {
        // (it may lie under the game's folder, whose settings for its projects are not meant for this one)
        foreach (string none in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" }) File.WriteAllText(Path.Combine(shell, none), "<Project />\n");
        static string Quoted(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        File.WriteAllText(Path.Combine(shell, "Start.cs"), Source(IsAndroid ? "Android.cs" : "IOS.cs").Replace("\"@Assembly\"", Quoted(assembly))
            .Replace("\"@Orientations\"", Quoted(Phone.Orientation switch { ExportOrientation.Landscape => "LandscapeLeft LandscapeRight", ExportOrientation.Portrait => "Portrait", _ => "LandscapeLeft LandscapeRight Portrait" })));
        File.WriteAllText(app, IsAndroid ? AndroidProject(executable, version) : IosProject(executable, version));
        byte[] icon = settings.Icon == null ? null : File.ReadAllBytes(IconPath());
        void Put(string path, byte[] data) { path = Path.Combine(shell, path); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllBytes(path, data); }
        if (IsAndroid)
        {
            foreach (var (name, size) in new[] { ("mdpi", 48), ("hdpi", 72), ("xhdpi", 96), ("xxhdpi", 144), ("xxxhdpi", 192) })
                if (icon != null) Put($"Resources/mipmap-{name}/ic_launcher.png", IconFile.Sized(icon, size));
            bool talks = Directory.EnumerateFiles(Path.Combine(shell, "managed"), "CodexNetworking.dll").Any();
            File.WriteAllText(Path.Combine(shell, "AndroidManifest.xml"), $"""
                <?xml version="1.0" encoding="utf-8"?>
                <manifest xmlns:android="http://schemas.android.com/apk/res/android" android:installLocation="auto">
                  <!-- Vulkan 1.3 -->
                  <uses-feature android:name="android.hardware.vulkan.version" android:version="0x00403000" android:required="true" />
                  <uses-feature android:name="android.hardware.touchscreen" android:required="false" />
                  <uses-feature android:name="android.hardware.gamepad" android:required="false" />
                {(talks ? "  <uses-permission android:name=\"android.permission.INTERNET\" />\n" : "")}  <application android:label="{SecurityElement.Escape(settings.Product)}"{(icon != null ? " android:icon=\"@mipmap/ic_launcher\"" : "")} android:appCategory="game" android:allowBackup="true">
                    <!-- A change that configChanges does not name ends the game: Android makes the activity anew, and SDL does not start twice. (It is here and
                         not in Start.cs because .NET's tools leave out the names they do not know.) -->
                    <activity android:name="codexshell.GameActivity" android:label="{SecurityElement.Escape(settings.Product)}" android:exported="true" android:launchMode="singleInstance"
                        android:screenOrientation="{Phone.Orientation switch { ExportOrientation.Landscape => "sensorLandscape", ExportOrientation.Portrait => "portrait", _ => "fullSensor" }}" android:theme="@android:style/Theme.NoTitleBar.Fullscreen"
                        android:configChanges="orientation|screenSize|smallestScreenSize|screenLayout|density|keyboard|keyboardHidden|navigation|touchscreen|uiMode|colorMode|locale|layoutDirection|grammaticalGender|fontScale|fontWeightAdjustment|assetsPaths|mcc|mnc">
                      <intent-filter>
                        <action android:name="android.intent.action.MAIN" />
                        <category android:name="android.intent.category.LAUNCHER" />
                      </intent-filter>
                    </activity>
                  </application>
                </manifest>

                """);
            return;
        }
        string[] held = Phone.Orientation switch { ExportOrientation.Landscape => ["UIInterfaceOrientationLandscapeLeft", "UIInterfaceOrientationLandscapeRight"], ExportOrientation.Portrait => ["UIInterfaceOrientationPortrait"], _ => ["UIInterfaceOrientationLandscapeLeft", "UIInterfaceOrientationLandscapeRight", "UIInterfaceOrientationPortrait"] };
        File.WriteAllText(Path.Combine(shell, "Info.plist"), Plist(
        [
            ("CFBundleDisplayName", settings.Product), ("LSRequiresIPhoneOS", true), ("UIRequiresFullScreen", true), ("UIStatusBarHidden", true), ("UIViewControllerBasedStatusBarAppearance", false), ("UILaunchStoryboardName", ""),
            ("UIRequiredDeviceCapabilities", new[] { "arm64", "metal" }), ("UISupportedInterfaceOrientations", held), ("NSHumanReadableCopyright", settings.Copyright), ("XSAppIconAssets", icon == null ? null : "Assets.xcassets/AppIcon.appiconset"),
        ]).Replace("<key>UILaunchStoryboardName</key><string></string>", "<key>UILaunchScreen</key><dict/>"));
        if (icon == null) return;
        Put("Assets.xcassets/AppIcon.appiconset/icon.png", IconFile.Sized(icon, 1024, opaque: true));
        Put("Assets.xcassets/AppIcon.appiconset/Contents.json", Encoding.UTF8.GetBytes("""{"images": [{"filename": "icon.png", "idiom": "universal", "platform": "ios", "size": "1024x1024"}], "info": {"author": "codex", "version": 1}}"""));
        Put("Assets.xcassets/Contents.json", Encoding.UTF8.GetBytes("""{"info": {"author": "codex", "version": 1}}"""));
    }

    /// <summary>What both projects say. No trimming: the engine finds components, systems and assets by reflection.</summary>
    string ShellCommon(string executable, string version)
    {
        var text = new StringBuilder();
        void Give(string name, string value) { if (value != null) text.Append($"    <{name}>{SecurityElement.Escape(value)}</{name}>\n"); }
        Give("OutputType", "Exe"); Give("RuntimeIdentifier", Runtime); Give("AssemblyName", executable + ".App"); Give("RootNamespace", "CodexShell"); Give("ImplicitUsings", "enable"); Give("Nullable", "disable"); Give("AllowUnsafeBlocks", "true"); Give("NuGetAudit", "false");
        Give("ApplicationId", PhoneIdentifier); Give("ApplicationTitle", settings.Product); Give("ApplicationDisplayVersion", IsAndroid ? version : Numbers(version)); Give("ApplicationVersion", settings.BuildNumber.ToString());
        foreach (var (name, value) in Phone.Properties) Give(name, value);
        return text.ToString();
    }

    const string References = """
          <ItemGroup>
            <Reference Include="managed/*.dll" />
          </ItemGroup>
        """;

    string AndroidProject(string executable, string version) => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <!-- Written by codex-export: the app around the game. Changes are lost with the next export. -->
          <PropertyGroup>
            <TargetFramework>net10.0-android</TargetFramework>
            <SupportedOSPlatformVersion>{settings.Android.MinimumApi}</SupportedOSPlatformVersion>
            <AndroidPackageFormats>apk;aab</AndroidPackageFormats>
            <AndroidManifest>AndroidManifest.xml</AndroidManifest>
            <PublishTrimmed>false</PublishTrimmed>
            <AndroidLinkMode>None</AndroidLinkMode>
            <RunAOTCompilation>false</RunAOTCompilation>
        {ShellCommon(executable, version)}  </PropertyGroup>
        {References}
          <ItemGroup>
            <PackageReference Include="{SdlPackage}" Version="{SdlVersion}" />
            <PackageReference Include="{OpenAlPackage}" Version="{OpenAlVersion}" />
          </ItemGroup>
        </Project>

        """;

    string IosProject(string executable, string version) => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <!-- Written by codex-export: the app around the game. Changes are lost with the next export. -->
          <PropertyGroup>
            <TargetFramework>net10.0-ios</TargetFramework>
            <SupportedOSPlatformVersion>{settings.IOS.MinimumVersion}</SupportedOSPlatformVersion>
            <BuildIpa>true</BuildIpa>
            <!-- All is compiled ahead of time; the interpreter runs what only comes to be while the game does. -->
            <MtouchLink>None</MtouchLink>
            <MtouchInterpreter>-all</MtouchInterpreter>
            <!-- The bindings ask for the functions of the libraries linked in by name. -->
            <MtouchNoSymbolStrip>true</MtouchNoSymbolStrip>
            <MtouchExtraArgs>--gcc_flags=-Wl,-export_dynamic</MtouchExtraArgs>
        {(settings.IOS.SignIdentity is { } key ? $"    <CodesignKey>{SecurityElement.Escape(key)}</CodesignKey>\n" : "")}{(settings.IOS.Provision is { } profile ? $"    <CodesignProvision>{SecurityElement.Escape(profile)}</CodesignProvision>\n" : "")}{ShellCommon(executable, version)}  </PropertyGroup>
        {References}
          <ItemGroup>
            <BundleResource Include="bundle/**" LogicalName="%(RecursiveDir)%(Filename)%(Extension)" />
            <PackageReference Include="{SdlPackage}" Version="{SdlVersion}" ExcludeAssets="all" GeneratePathProperty="true" />
            <PackageReference Include="{OpenAlPackage}" Version="{OpenAlVersion}" ExcludeAssets="all" GeneratePathProperty="true" />
            <PackageReference Include="{MoltenVk}" Version="{MoltenVkVersion}" ExcludeAssets="all" GeneratePathProperty="true" />
            <NativeReference Include="$(Pkgppy_SDL3-CS)/runtimes/ios/native/SDL3.xcframework" Kind="Framework" />
            <NativeReference Include="$(PkgMonoGame_Library_OpenAL)/runtimes/ios-arm64/native/libopenal.a" Kind="Static" ForceLoad="true" IsCxx="true" Frameworks="AudioToolbox CoreAudio AVFoundation CoreFoundation Foundation" />
            <NativeReference Include="$(PkgSilk_NET_MoltenVK_Native)/runtimes/ios/native/libMoltenVK.a" Kind="Static" ForceLoad="true" IsCxx="true" Frameworks="Metal QuartzCore IOSurface CoreGraphics Foundation UIKit" />
            <NativeReference Include="natives/*.a" Kind="Static" ForceLoad="true" IsCxx="true" />
          </ItemGroup>
        </Project>

        """;

    void WriteAppRequirements(string part, string executable) => File.WriteAllText(Path.Combine(part, Requirements), $"{settings.Product} needs\n\n" + (IsAndroid
        ? $"- Android with API level {settings.Android.MinimumApi} or later on a 64-bit ARM processor\n- Vulkan 1.3\n"
        : $"- iOS or iPadOS {settings.IOS.MinimumVersion} or later\n") + (settings.ProjectOnly ? $"\nThis is the project of the app. Build it with: dotnet publish {executable}.csproj -c Release\n" : ""));
}
