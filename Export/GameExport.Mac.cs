using System.Diagnostics;
using System.Security;

namespace CodexEngine.Export;

// The .app of macOS. Contents/MacOS holds only the small program that starts .NET; everything else is in Contents/Resources, because Apple's signature
// takes each file beside the program for a program, while files under Resources are only counted. .NET takes the folder of the game's assembly for the
// program's, so the game finds its content beside itself as on the other systems.
public sealed partial class GameExport
{
    // Vulkan over Apple's Metal: macOS has no Vulkan of its own.
    const string MoltenVk = "Silk.NET.MoltenVK.Native", MoltenVkVersion = "2.23.0", MacVulkan = "libvulkan.1.dylib";

    string MacHost(string work) => Path.Combine(work, "machost");

    /// <summary>For the publish: MoltenVK, and the starting program made to look for the game in Resources. The SDK signs it, on any system: Apple's processors run nothing unsigned.</summary>
    string MacTargets(string work) => $"""
              <ItemGroup Condition="'$(_CodexExports)' == 'true'">
                <PackageReference Include="{MoltenVk}" Version="{MoltenVkVersion}" />
              </ItemGroup>
              <Target Name="CodexExportMacHost" AfterTargets="Publish" DependsOnTargets="_GetAppHostPaths" Condition="'$(_CodexExports)' == 'true'">
                <CreateAppHost AppHostSourcePath="$(AppHostSourcePath)" AppHostDestinationPath="{SecurityElement.Escape(MacHost(work))}" AppBinaryName="../Resources/$(AssemblyName)$(TargetExt)"
                               IntermediateAssembly="@(IntermediateAssembly->'%(FullPath)')" WindowsGraphicalUserInterface="false" EnableMacOSCodeSign="true" />
              </Target>

        """;

    Version MacVersion(string files)
    {
        if (settings.MacOS.MinimumVersion is not { } said) return Newest(files, "*.dylib", NativeFiles.MacOS) ?? new(14, 0);
        return Version.TryParse(said, out var version) ? version : throw new InvalidDataException($"\"MinimumVersion\" of macOS is {said}, which is not like 15.0");
    }

    void MakeApp(string app, string executable, string version, string work)
    {
        string contents = Path.Combine(app, "Contents"), files = Path.Combine(contents, "Resources"), programs = Path.Combine(contents, "MacOS");
        Directory.CreateDirectory(programs);
        if (!File.Exists(MacHost(work))) throw new InvalidDataException("the publish made no program for macOS: does the project turn \"UseAppHost\" off?");
        File.Delete(Path.Combine(files, executable));
        File.Move(MacHost(work), Path.Combine(programs, executable), overwrite: true);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(programs, executable), (UnixFileMode)Convert.ToInt32("755", 8));
        // The bindings and SDL both look for this name, and have to find the same library (SDL3_FNAPlatform.ProgramInit).
        string molten = Path.Combine(files, "libMoltenVK.dylib");
        if (!File.Exists(molten)) throw new InvalidDataException($"the publish brought no libMoltenVK.dylib, of {MoltenVk}: macOS has no Vulkan without it");
        File.Move(molten, Path.Combine(files, MacVulkan), overwrite: true);

        string icon = null;
        if (settings.Icon != null)
        {
            if (settings.Icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) File.WriteAllBytes(Path.Combine(files, icon = "game.icns"), IconFile.ToIcns(File.ReadAllBytes(IconPath())));
            else Warn("macOS shows no icon: it is made of a .png, and \"Icon\" names none");
        }
        string identifier = settings.Identifier ?? $"game.{Letters(settings.Company, "company")}.{Letters(settings.Product, "game")}";
        CheckIdentifier(identifier, "-");
        File.WriteAllText(Path.Combine(contents, "Info.plist"), Plist(
        [
            ("CFBundleName", settings.Product), ("CFBundleDisplayName", settings.Product), ("CFBundleIdentifier", identifier), ("CFBundleExecutable", executable), ("CFBundlePackageType", "APPL"),
            ("CFBundleInfoDictionaryVersion", "6.0"), ("CFBundleShortVersionString", Numbers(version)), ("CFBundleVersion", settings.BuildNumber.ToString()), ("CFBundleIconFile", icon),
            ("LSMinimumSystemVersion", MacVersion(files).ToString()), ("LSApplicationCategoryType", settings.MacOS.Category), ("NSHumanReadableCopyright", settings.Copyright), ("NSHighResolutionCapable", true), ("NSPrincipalClass", "NSApplication"),
        ]));
        File.WriteAllText(Path.Combine(contents, "PkgInfo"), "APPL????");
        SignApp(app, work);
    }

    /// <summary>What a name leaves for an identifier.</summary>
    static string Letters(string name, string none)
    {
        string left = new((name ?? "").ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        return left.Length == 0 ? none : char.IsAsciiLetter(left[0]) ? left : "g" + left;
    }

    static void CheckIdentifier(string identifier, string also)
    {
        var parts = identifier.Split('.');
        if (parts.Length < 2 || parts.Any(p => p.Length == 0 || !char.IsAsciiLetter(p[0]) || p.Any(c => !char.IsAsciiLetterOrDigit(c) && !also.Contains(c))))
            throw new InvalidDataException($"\"{identifier}\" is no identifier for this platform: it is like com.company.game, each part of letters and digits{(also.Length > 0 ? $" and {also}" : "")} and starting with a letter");
    }

    /// <summary>The version without its label: Apple takes only numbers.</summary>
    static string Numbers(string version) => version.Split('-', '+')[0];

    static string Plist(IEnumerable<(string Key, object Value)> keys)
    {
        static string Of(object value) => value switch
        {
            bool b => b ? "<true/>" : "<false/>",
            string[] list => $"<array>{string.Concat(list.Select(Of))}</array>",
            _ => $"<string>{SecurityElement.Escape(value.ToString())}</string>",
        };
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
            {string.Join("\n", keys.Where(k => k.Value != null).Select(k => $"  <key>{k.Key}</key>{Of(k.Value)}"))}
            </dict></plist>

            """;
    }

    void SignApp(string app, string work)
    {
        var mac = settings.MacOS;
        if (!OperatingSystem.IsMacOS())
        {
            Warn("the .app is not signed as a whole, which only a Mac can do: players' Macs refuse it when it was downloaded. Export on a Mac with \"MacOS\": { \"SignIdentity\", \"NotaryProfile\" } for them");
            return;
        }
        string rights = mac.Entitlements != null ? Path.GetFullPath(Path.Combine(project.Root, mac.Entitlements)) : Path.Combine(work, "entitlements.plist");
        // (.NET writes code while it runs)
        if (mac.Entitlements == null) File.WriteAllText(rights, Plist([("com.apple.security.cs.allow-jit", true), ("com.apple.security.cs.allow-unsigned-executable-memory", true), ("com.apple.security.cs.disable-library-validation", true)]));
        else if (!File.Exists(rights)) throw new InvalidDataException($"no entitlements {rights}");
        void Sign(string what, bool program)
        {
            List<string> with = ["--force", "--sign", mac.SignIdentity ?? "-"];
            if (mac.SignIdentity != null) with.AddRange(["--timestamp", "--options", "runtime"]);
            if (program) with.AddRange(["--entitlements", rights]);
            Call("codesign", [.. with, what]);
        }
        // From the inside out: the signature of the whole counts those of its parts.
        foreach (string file in Directory.GetFiles(app, "*.dylib", SearchOption.AllDirectories)) Sign(file, false);
        Sign(app, true);
        Call("codesign", ["--verify", "--deep", "--strict", app]);
        if (mac.SignIdentity == null) { Warn("the .app is signed for no one: it runs on this Mac, and players' Macs refuse it when it was downloaded. \"MacOS\": { \"SignIdentity\" } names your certificate"); return; }
        if (mac.NotaryProfile == null) { Warn("the .app is signed but not notarized: Macs warn of it when it was downloaded. \"MacOS\": { \"NotaryProfile\" } names the profile of notarytool"); return; }
        string sent = Path.Combine(work, "notarize.zip");
        Call("ditto", ["-c", "-k", "--keepParent", app, sent]);
        Call("xcrun", ["notarytool", "submit", sent, "--keychain-profile", mac.NotaryProfile, "--wait"]);
        // (Apple's no is no error of the call above; without a ticket this one fails)
        Call("xcrun", ["stapler", "staple", app]);
        File.Delete(sent);
    }

    void Call(string program, string[] args)
    {
        if (Run(new ProcessStartInfo(program, args) { WorkingDirectory = project.Root }, log) is not 0 and var code) throw new InvalidDataException($"{program} ended with {code}");
    }
}
