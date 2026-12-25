using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CodexEngine.Import;
using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Export;

/// <summary>What an export made.</summary>
/// <param name="Folder">The game.</param>
/// <param name="Program">Its program's full path.</param>
/// <param name="Archive">The packed folder, or null.</param>
public sealed record ExportResult(string Folder, string Program, string Version, long Size, int Files, string Archive, IReadOnlyList<string> Warnings);

/// <summary>
/// Makes a folder for players of a project: imports, <c>dotnet publish</c> for the platform with .NET inside, the content by rules, icon and version,
/// licences, a manifest. For macOS the game is an .app in that folder (GameExport.Mac.cs), for phones an app is built around it (GameExport.Mobile.cs). The game is put together beside its place and takes it when all is well, so a failed export leaves the last one as it was.
/// Failing is an <see cref="InvalidDataException"/> or an <see cref="IOException"/> that says what to do.
/// </summary>
public sealed partial class GameExport
{
    public const string Manifest = "codex-export.json", Requirements = "REQUIREMENTS.txt";
    const string ProgramAbove = "ProgramAbove.targets";
    public const string VcRuntimeAddress = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    readonly ImportProject project;
    readonly ExportSettings settings;
    readonly string dotnet;
    readonly Action<string> log;
    readonly List<string> warnings = new();

    ExportPlatform Platform => settings.Platform;
    string Runtime => Platform.Runtime();
    /// <summary>The folder for all but the program. An .app and the apps of phones have their own order.</summary>
    string Folder => Platform is ExportPlatform.Windows or ExportPlatform.Linux ? settings.Folder : "";
    /// <summary>The program's file name.</summary>
    string FileOf(string executable) => Platform == ExportPlatform.Windows ? executable + ".exe" : executable;

    /// <param name="dotnet">The dotnet with a .NET 10 SDK, or null for the one found (<see cref="FindDotNet"/>).</param>
    public GameExport(ImportProject project, ExportSettings settings, string dotnet, Action<string> log)
    {
        this.project = project; this.settings = settings; this.dotnet = dotnet ?? FindDotNet(); this.log = log;
    }

    void Warn(string line) { warnings.Add(line); log("warning: " + line); }

    /// <summary>The dotnet that runs this, one named by DOTNET_ROOT, the one on PATH, or the engine's own (.tools).</summary>
    public static string FindDotNet()
    {
        string name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)) return host;
        IEnumerable<string> folders = [Environment.GetEnvironmentVariable("DOTNET_ROOT"), .. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)];
        foreach (string folder in folders)
        {
            if (string.IsNullOrEmpty(folder)) continue;
            string file = Path.Combine(folder, name);
            if (!File.Exists(file)) continue;
            // (a link on PATH points to where the SDKs are; a runtime alone cannot build)
            string real = File.ResolveLinkTarget(file, returnFinalTarget: true)?.FullName ?? file;
            if (Directory.Exists(Path.Combine(Path.GetDirectoryName(real), "sdk"))) return real;
        }
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent)
        {
            var tools = new DirectoryInfo(Path.Combine(at.FullName, ".tools"));
            if (tools.Exists && tools.EnumerateFiles(name, SearchOption.AllDirectories).FirstOrDefault() is { } found) return found.FullName;
        }
        throw new InvalidDataException("no dotnet with an SDK found: name one with --dotnet");
    }

    public ExportResult Run()
    {
        var clock = Stopwatch.StartNew();
        if (settings.Project == null) throw new InvalidDataException($"{ImportProject.FileName} names no program to export: \"Export\": {{ \"Project\": \"<the game's .csproj>\" }}");
        string program = Path.GetFullPath(Path.Combine(project.Root, settings.Project));
        if (!File.Exists(program)) throw new InvalidDataException($"no {program}");
        if (settings.Version != null && !System.Version.TryParse(settings.Version.Split('-', '+')[0], out _)) throw new InvalidDataException($"the version {settings.Version} is not like 1.2.3 or 1.2.3-beta");

        var known = Ask(program);
        if (known["OutputType"].ToLowerInvariant() is not ("exe" or "winexe")) throw new InvalidDataException($"{settings.Project} is a library: name the game's program under \"Export\", \"Project\"");
        string executable = settings.Executable ?? known["AssemblyName"];
        if (executable.AsSpan().IndexOfAny("\\/:*?\"<>|") >= 0) throw new InvalidDataException($"\"{executable}\" cannot be a program's name");
        if (settings.Folder.AsSpan().IndexOfAny("\\/:*?\"<>|") >= 0 || settings.Folder.Trim(' ', '.') != settings.Folder) throw new InvalidDataException($"\"Folder\": \"{settings.Folder}\" cannot be a folder's name");
        if (settings.Sign != null && !settings.Sign.Contains("{file}")) throw new InvalidDataException("\"Sign\" does not say where the file goes: signtool sign ... \"{file}\"");
        string version = settings.Version ?? known["Version"];
        string to = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(project.Root, settings.Out ?? "Export/" + executable + (Platform == ExportPlatform.Windows ? "" : "-" + Platform.Word()))));
        CheckPlace(to);
        if (settings.BuildNumber < 1) throw new InvalidDataException("\"BuildNumber\" starts at 1");
        if (Platform.IsMobile()) CheckMobile();
        log($"exporting {settings.Product} {version} for {Runtime} to {to}");

        foreach (string line in settings.Before) Execute(line);
        Import();
        // (before the publish, which takes minutes, to say early what may be missing after it)
        var content = settings.CopyContent ? ChooseContent() : null;

        string part = to + ".codex-part", work = Path.Combine(project.Root, ".codex", "export");
        if (Directory.Exists(part)) Directory.Delete(part, true);
        Directory.CreateDirectory(work);
        // (all but the program and what a player reads)
        string inside = Path.Combine(part, Folder);
        try
        {
            if (Platform.IsMobile()) return Mobile(program, executable, known["AssemblyName"], version, to, part, work, content, clock);
            // (what .NET takes for the program's folder: the content is beside it)
            string app = Platform == ExportPlatform.MacOS ? Path.Combine(part, executable + ".app") : null, files = app == null ? inside : Path.Combine(app, "Contents", "Resources");
            // (where the program is after the publish)
            string above = app == null ? part : files;
            Publish(program, version, files, work);
            Tidy(above, files, executable, known["AssemblyName"], out var symbols);
            Fill(files, content);
            Check(files, Path.Combine(above, FileOf(executable)));
            Notices(files, known["ProjectAssetsFile"]);
            WriteRequirements(part, files);
            if (app != null) MakeApp(app, executable, version, work);
            else if (Platform == ExportPlatform.Linux && settings.Icon?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) == true) File.Copy(IconPath(), Path.Combine(part, executable + ".png"), overwrite: true);
            if (Platform == ExportPlatform.Windows) Sign(part);
            string started = app == null ? FileOf(executable) : $"{executable}.app/Contents/MacOS/{executable}";
            return Finish(part, to, executable, version, started, symbols, clock);
        }
        finally { if (Directory.Exists(part)) Directory.Delete(part, true); }
    }

    /// <summary>The record, then the game takes its place, and is packed.</summary>
    ExportResult Finish(string part, string to, string executable, string version, string program, List<(string Path, byte[] Data)> symbols, Stopwatch clock)
    {
        var files = WriteManifest(part, program, version);
        Place(part, to, symbols);
        long size = files.Sum(f => f.Size);
        Report(files);
        string archive = !settings.Zip || Platform.IsMobile() ? null : Platform == ExportPlatform.Windows ? Zip(to, executable, version) : Tar(to, executable, version);
        program = Path.Combine(to, program);
        log($"exported {files.Count} files, {Size(size)}, in {clock.Elapsed.TotalSeconds:0} s: {program}");
        return new(to, program, version, size, files.Count, archive, warnings);
    }

    void Fill(string files, List<string> content)
    {
        string place = Path.GetFullPath(Path.Combine(files, settings.ContentFolder));
        if (content == null) { TrimContent(place); return; }
        // (chosen again: a build that bakes, as Tools/GameContent.targets has it, may have replaced some of them)
        content = Chosen(out _);
        CheckContent(content, last: true);
        CopyContent(content, place);
    }

    // ---------------------------------------------------------------- before the publish
    /// <summary>Only a folder that is empty or an earlier export is written over.</summary>
    void CheckPlace(string to)
    {
        static bool Holds(string folder, string path) => (path + Path.DirectorySeparatorChar).StartsWith(folder + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (Holds(to, Path.TrimEndingDirectorySeparator(project.Root))) throw new InvalidDataException($"{to} holds the project: name another folder");
        if (Holds(Path.TrimEndingDirectorySeparator(project.Content), to)) throw new InvalidDataException($"{to} is in the content folder: name another");
        if (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any() && !File.Exists(Path.Combine(to, Manifest))) throw new InvalidDataException($"{to} is there and is no export (it has no {Manifest}): name another folder, or empty it");
    }

    void Execute(string line)
    {
        log("> " + line);
        // (cmd takes its line as it is, quotes and all)
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", $"/d /s /c \"{line}\"") : new ProcessStartInfo("/bin/sh", ["-c", line]);
        start.WorkingDirectory = project.Root;
        if (Run(start, log) is not 0 and var code) throw new InvalidDataException($"it ended with {code}: {line}");
    }

    void Import()
    {
        if (project.Sources.Length == 0) return;
        var registry = new ImporterRegistry();
        foreach (var assembly in project.LoadAssemblies(dll => Warn($"{project.KeyOf(dll)} is not built, so its importers are not used"))) registry.Register(assembly);
        var report = new ImportRun(project, registry).Run(new ImportOptions(), r => { if (r.State != ImportState.UpToDate) log($"import: {r.Source}: {(r.State == ImportState.Failed ? r.Error : r.Reason)}"); });
        foreach (string gone in report.Gone) Warn($"{gone} is gone, but what it became is still in the content: codex-import --clean deletes that");
        if (report.Count(ImportState.Failed) is > 0 and var failed) throw new InvalidDataException($"{failed} sources did not import");
        log($"imports: {report.Count(ImportState.Imported)} made, {report.Count(ImportState.UpToDate)} up to date");
    }

    /// <summary>A content file that stays out: of a tool, of a scene's source, or named so.</summary>
    Func<string, bool> Left()
    {
        var tools = settings.KeepToolFiles ? new FilePatterns() : new FilePatterns(ExportSettings.ToolFiles);
        var exclude = new FilePatterns(settings.Exclude);
        // (folders of sources that lie in the content, and scenes, from the content folder)
        var folders = project.Sources.Append(settings.Scenes == SceneExport.Source ? null : settings.ScenesFolder).Where(f => f != null).Select(f => Path.GetRelativePath(project.Content, f).Replace('\\', '/') + "/")
            .Where(f => !f.StartsWith("../") && f != "./" && !Path.IsPathRooted(f)).ToArray();
        return path => tools.Match(path) || exclude.Match(path) || folders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The content files that go along, from the content folder.</summary>
    List<string> ChooseContent()
    {
        if (!Directory.Exists(project.Content)) throw new InvalidDataException($"no content folder {project.Content}");
        var chosen = Chosen(out int all);
        CheckContent(chosen, last: false);
        log($"content: {chosen.Count} of {all} files");
        return chosen;
    }

    List<string> Chosen(out int count)
    {
        var include = new FilePatterns(settings.Include);
        var left = Left();
        var all = Directory.EnumerateFiles(project.Content, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(project.Content, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
        count = all.Count;
        return all.Where(f => include.Match(f) && !left(f)).ToList();
    }

    /// <summary>Whether all is there that has to be. Before the publish what is missing is only said: a build with Tools/GameContent.targets makes it, in a fresh checkout for the first time.</summary>
    void CheckContent(List<string> chosen, bool last)
    {
        var missing = settings.Required.Where(r => !chosen.Any(new FilePatterns(r).Match)).Select(r => $"no content file is {r}, which is required").ToList();
        if (settings.Scenes == SceneExport.Baked)
            foreach (string key in SceneSource.Keys(settings.ScenesFolder))
            {
                string folder = $"Baked/Scenes/{key}/";
                var baked = chosen.Where(f => f.StartsWith(folder, StringComparison.OrdinalIgnoreCase)).ToList();
                if (baked.Count == 0) { missing.Add($"the scene {key} is not baked: CodexEditor.exe --bake {key}"); continue; }
                if (!last) continue;
                // (only a hint: a fresh checkout gives all files one time)
                DateTime made = baked.Max(f => File.GetLastWriteTimeUtc(Path.Combine(project.Content, f)));
                if (Directory.EnumerateFiles(Path.Combine(settings.ScenesFolder, key), "*", SearchOption.AllDirectories).Any(f => File.GetLastWriteTimeUtc(f) > made.AddSeconds(2))) Warn($"the scene {key} was changed after its bake");
            }
        if (missing.Count == 0) return;
        if (last) throw new InvalidDataException(string.Join(Environment.NewLine, missing));
        log("the game's build has to make what is not there yet, or the export ends after it:");
        foreach (string line in missing) log("  " + line);
    }

    // ---------------------------------------------------------------- the publish
    List<string> Common()
    {
        // (for a phone the game's own assemblies are made for no system: the app around them brings .NET)
        var with = new List<string> { "-p:Configuration=" + settings.Configuration, "-p:RuntimeIdentifier=" + (Platform.IsMobile() ? "" : Runtime), "-p:SelfContained=" + (Platform.IsMobile() ? "false" : "true"), "-p:NuGetAudit=false" };
        if (Platform.IsMobile()) with.Add("-p:UseAppHost=false");
        foreach (var (name, value) in settings.Properties) with.Add($"-p:{name}={value.Replace(";", "%3B")}");
        // (last, so that nothing above turns it on: the way the editor plays the game is not for players)
        with.Add("-p:CodexDevLink=false");
        return with;
    }

    /// <summary>What the program's project says of itself.</summary>
    Dictionary<string, string> Ask(string program)
    {
        var start = new ProcessStartInfo(dotnet, ["msbuild", program, "-nologo", "-getProperty:OutputType,AssemblyName,Version,ProjectAssetsFile", .. Common()]) { WorkingDirectory = project.Root };
        var said = new StringBuilder();
        int code = Run(start, line => said.AppendLine(line));
        string text = said.ToString();
        int open = text.IndexOf('{');
        if (code != 0 || open < 0) throw new InvalidDataException($"{settings.Project} cannot be read:{Environment.NewLine}{text.Trim()}");
        using var answer = JsonDocument.Parse(text[open..(text.LastIndexOf('}') + 1)]);
        return answer.RootElement.GetProperty("Properties").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
    }

    string IconPath()
    {
        string icon = Path.GetFullPath(Path.Combine(project.Root, settings.Icon));
        return File.Exists(icon) ? icon : throw new InvalidDataException($"no icon {icon}");
    }

    void Publish(string program, string version, string part, string work)
    {
        string targets = Path.Combine(work, "export.targets");
        using (var from = typeof(GameExport).Assembly.GetManifestResourceStream(ProgramAbove))
        using (var to = File.Create(Path.Combine(work, ProgramAbove))) from.CopyTo(to);
        File.WriteAllText(targets, Targets(program, version, work));
        var start = new ProcessStartInfo(dotnet,
        [
            "publish", program, "-o", part, "--nologo", "-v", "minimal", "-nodeReuse:false", "-p:CustomBeforeMicrosoftCommonTargets=" + targets, "-p:PublishDocumentationFiles=false",
            "-p:PublishReferencesDocumentationFiles=false", "-p:CreateHardLinksForPublishFilesIfPossible=false", "-p:CreateSymbolicLinksForPublishFilesIfPossible=false", .. Common(),
        ]) { WorkingDirectory = project.Root };
        if (Run(start, log) is not 0 and var code) throw new InvalidDataException($"the publish ended with {code}");
    }

    /// <summary>
    /// What only the program's own project is given: a property on the command line would reach every project it references. The file is read after the
    /// project's own text, so it comes before what that says.
    /// </summary>
    string Targets(string program, string version, string work)
    {
        var give = new StringBuilder();
        static string Safe(string text) => SecurityElement.Escape(text.Replace("%", "%25").Replace("$", "%24").Replace("@", "%40").Replace(";", "%3B").Replace("'", "%27"));
        void Give(string name, string value) { if (!string.IsNullOrEmpty(value)) give.AppendLine($"    <{name}>{Safe(value)}</{name}>"); }
        if (settings.Version != null)
        {
            var numbers = System.Version.Parse(version.Split('-', '+')[0]);
            Give("Version", version);
            Give("FileVersion", $"{numbers.Major}.{numbers.Minor}.{Math.Max(0, numbers.Build)}.{Math.Max(0, numbers.Revision)}");
            Give("InformationalVersion", version);
            Give("IncludeSourceRevisionInInformationalVersion", "false");
        }
        Give("Product", settings.Product);
        // (what the task manager shows)
        Give("AssemblyTitle", settings.Description ?? settings.Product);
        Give("Description", settings.Description); Give("Company", settings.Company); Give("Copyright", settings.Copyright);
        Give("OutputType", settings.Console ? "Exe" : "WinExe");
        Give("CodexProgramAbove", Folder.Length > 0 ? "true" : "false");
        if (settings.Icon != null)
        {
            string icon = IconPath();
            if (!icon.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                string made = Path.Combine(work, "game.ico");
                File.WriteAllBytes(made, IconFile.FromPng(File.ReadAllBytes(icon)));
                icon = made;
            }
            Give("ApplicationIcon", icon);
        }
        // The small program that starts the game is kept between builds, whether it has a console or not: it is made again here, and once more by the next build.
        return $"""
            <Project>
              <PropertyGroup Condition="'$(MSBuildProjectFullPath)' == '{Safe(program)}'">
                <_CodexExports>true</_CodexExports>
            {give}  </PropertyGroup>
              <ItemGroup Condition="'$(_CodexExports)' == 'true' And '$(OutputType)' == 'Exe'">
                <RuntimeHostConfigurationOption Include="CodexEngine.KeepConsole" Value="true" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory){ProgramAbove}" Condition="'$(_CodexExports)' == 'true' And '$(_CodexProgramAboveKnown)' != 'true'" />
              <Target Name="CodexExportFreshHost" BeforeTargets="_CreateAppHost" DependsOnTargets="_GetAppHostPaths" Condition="'$(_CodexExports)' == 'true'">
                <Delete Files="$(AppHostIntermediatePath)" />
              </Target>
              <Target Name="CodexExportLeaveNoHost" AfterTargets="Publish" Condition="'$(_CodexExports)' == 'true' And '$(AppHostIntermediatePath)' != ''">
                <Delete Files="$(AppHostIntermediatePath)" />
              </Target>
            {(Platform == ExportPlatform.MacOS ? MacTargets(work) : "")}</Project>
            """;
    }

    // ---------------------------------------------------------------- after it
    /// <summary>Takes out what is not for players, and gives the program its name.</summary>
    /// <param name="symbols">The debug symbols, by their path in the game, when they are kept.</param>
    /// <param name="part">What is being made; the program is there.</param>
    /// <param name="inside">Where the rest of it is, the same when "Folder" is empty.</param>
    void Tidy(string part, string inside, string executable, string assembly, out List<(string Path, byte[] Data)> symbols)
    {
        symbols = settings.Symbols ? new() : null;
        // (the shader compiler comes along with games that make their effects themselves; the logs with those that were run where they are built)
        var remove = new FilePatterns([.. settings.Remove, "CodexEngine.ShaderCompiler", "CodexEngine.ShaderCompiler.*", "codex-*.dll", "codex-*.exe", "codex-*.deps.json", "codex-*.runtimeconfig.json", "codex-import", "codex-bake", "*.lib", "*.exp", "crash.log", "vulkan-validation.log", "createdump.exe", "createdump"]);
        foreach (string file in Directory.GetFiles(inside, "*", SearchOption.AllDirectories))
        {
            string path = Path.GetRelativePath(inside, file).Replace('\\', '/');
            if (path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) symbols?.Add((path, File.ReadAllBytes(file)));
            else if (!remove.Match(path)) continue;
            File.Delete(file);
        }
        if (Platform.IsMobile()) return;
        string made = Path.Combine(part, FileOf(assembly)), wanted = Path.Combine(part, FileOf(executable));
        if (File.Exists(made) && made != wanted) File.Move(made, wanted, overwrite: true);
        if (!File.Exists(wanted)) throw new InvalidDataException($"the publish made no {Path.GetFileName(made)}: does the project start its program in a way of its own? Then name that file with \"Executable\"");
    }

    void CopyContent(List<string> files, string to)
    {
        // What the publish copied out of the project's content and the rules leave out goes; what the engine put there stays.
        var chosen = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(to))
            foreach (string file in Directory.GetFiles(to, "*", SearchOption.AllDirectories))
            {
                string path = Path.GetRelativePath(to, file).Replace('\\', '/');
                if (!chosen.Contains(path) && File.Exists(Path.Combine(project.Content, path))) File.Delete(file);
            }
        foreach (string path in files)
        {
            string at = Path.Combine(to, path);
            Directory.CreateDirectory(Path.GetDirectoryName(at));
            File.Copy(Path.Combine(project.Content, path), at, overwrite: true);
        }
        if (Directory.Exists(to)) DropEmpty(to);
    }

    /// <summary>The rules for content that the game's own publish copied.</summary>
    void TrimContent(string folder)
    {
        var there = Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).ToList() : [];
        var left = Left();
        foreach (string path in there.Where(left)) File.Delete(Path.Combine(folder, path));
        CheckContent(there.Where(p => !left(p)).ToList(), last: true);
        if (there.Count > 0) DropEmpty(folder);
    }

    static void DropEmpty(string folder)
    {
        foreach (string under in Directory.GetDirectories(folder)) { DropEmpty(under); if (!Directory.EnumerateFileSystemEntries(under).Any()) Directory.Delete(under); }
    }

    void Check(string part, string exe)
    {
        if (Platform == ExportPlatform.Windows && !settings.Console && !PortableExecutable.IsWindowed(exe)) throw new InvalidDataException($"{Path.GetFileName(exe)} opens a console window though \"Console\" is off: does the project make its program in a way of its own?");
        var engine = Directory.GetFiles(part, "CodexEngine.Runtime.dll", SearchOption.AllDirectories);
        if (engine.Length == 0) Warn("no CodexEngine.Runtime.dll in the game (a single file?), so it is not checked that the editor's link is left out");
        foreach (string dll in engine)
            if (PortableExecutable.Constant(dll, "CodexEngine.DevLink", "DevLinkServer", "Compiled") == true)
                throw new InvalidDataException("the engine in this game was built with the editor's link (CodexDevLink), which lets other programs into it: take what sets it out of the game's projects");
    }

    void Notices(string part, string assets, IEnumerable<(string Id, string Version)> more = null)
    {
        var folders = new List<string>();
        if (assets != null && File.Exists(assets))
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(assets));
            if (document.RootElement.TryGetProperty("packageFolders", out var its)) folders.AddRange(its.EnumerateObject().Select(f => f.Name));
        }
        if (folders.Count == 0) folders.Add(Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages"));
        var own = new List<string>();
        foreach (string pattern in settings.Notices)
        {
            string whole = Path.GetFullPath(Path.Combine(project.Root, pattern));
            var found = File.Exists(whole) ? [whole] : Directory.Exists(Path.GetDirectoryName(whole)) ? Directory.GetFiles(Path.GetDirectoryName(whole), Path.GetFileName(whole)) : [];
            if (found.Length == 0) throw new InvalidDataException($"no notice {pattern}");
            own.AddRange(found);
        }
        foreach (string line in NoticeGathering.Gather(part, folders, own, settings.Product, more)) Warn(line);
    }

    /// <summary>Whether players need the Visual C++ runtime installed; with <see cref="VcRuntimeExport.AppLocal"/> its libraries are put beside the program.</summary>
    bool Natives(string part)
    {
        var there = Directory.GetFiles(part, "*.dll", SearchOption.AllDirectories);
        var have = there.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var needed = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        void Need(string file) { foreach (string import in PortableExecutable.Imports(File.ReadAllBytes(file))) if (PortableExecutable.IsVcRuntime(import) && !have.Contains(import)) needed.Add(import); }
        foreach (string dll in there) Need(dll);
        if (needed.Count == 0) return false;
        if (settings.VcRuntime == VcRuntimeExport.Require)
        {
            log($"players need the Visual C++ runtime ({string.Join(", ", needed)}): said in {Requirements}");
            return true;
        }
        string from = VcFolder();
        while (needed.Min is { } name)
        {
            needed.Remove(name);
            string file = Path.Combine(from, name.ToLowerInvariant());
            if (!File.Exists(file)) throw new InvalidDataException($"no {name} in {from}");
            File.Copy(file, Path.Combine(part, name.ToLowerInvariant()), overwrite: true);
            have.Add(name);
            // (they need each other)
            Need(file);
        }
        log("the Visual C++ runtime goes along, from " + from);
        return false;
    }

    /// <summary>
    /// The folder of Visual Studio with the libraries that whoever has a licence for it may give away with a program (its REDIST list). Those in
    /// Windows' own folder are not taken: they are the PC's, of whatever version, and that list does not name them.
    /// </summary>
    string VcFolder()
    {
        if (settings.VcRuntimeFolder != null)
        {
            string named = Path.GetFullPath(Path.Combine(project.Root, settings.VcRuntimeFolder));
            return Directory.Exists(named) ? named : throw new InvalidDataException($"no folder {named}");
        }
        var roots = new List<string>();
        if (Environment.GetEnvironmentVariable("VCToolsRedistDir") is { Length: > 0 } tools) roots.Add(tools);
        string where = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (File.Exists(where))
            Run(new ProcessStartInfo(where, ["-latest", "-products", "*", "-property", "installationPath"]), line =>
            {
                string redist = Path.Combine(line.Trim(), "VC", "Redist", "MSVC");
                if (line.Trim().Length > 0 && Directory.Exists(redist)) roots.AddRange(Directory.GetDirectories(redist).Where(d => System.Version.TryParse(Path.GetFileName(d), out _)).OrderByDescending(d => System.Version.Parse(Path.GetFileName(d))));
            });
        foreach (string root in roots)
            if (Directory.Exists(Path.Combine(root, "x64")) && Directory.GetDirectories(Path.Combine(root, "x64"), "Microsoft.VC*.CRT").FirstOrDefault() is { } found) return found;
        throw new InvalidDataException("\"VcRuntime\": \"AppLocal\" needs Visual Studio's folder with the libraries that may be given away: install its C++ tools, or name the folder with \"VcRuntimeFolder\"");
    }

    void WriteRequirements(string part, string files)
    {
        string text = Platform switch
        {
            ExportPlatform.Windows => "- Windows 10 or later, 64 bit\n- a graphics card with a current driver (Vulkan 1.3)\n" +
                (Natives(files) ? $"- the Microsoft Visual C++ runtime (2015-2022, x64). Most PCs have it. If the game does not start, install it from\n  {VcRuntimeAddress}\n" : ""),
            ExportPlatform.Linux => $"- a 64-bit Linux for Intel and AMD processors with glibc {Newest(files, "*.so*", NativeFiles.Glibc) ?? new(2, 27)} or later\n- a graphics card with a current driver for Vulkan 1.3, and Vulkan's loader (libvulkan.so.1)\n- the libraries ICU and OpenSSL, which nearly every desktop has\n",
            _ => $"- a Mac with an Apple processor (M1 or later)\n- macOS {MacVersion(files)} or later\n",
        };
        text = $"{settings.Product} needs\n\n{text}\n.NET does not have to be installed.\n";
        File.WriteAllText(Path.Combine(part, Requirements), Platform == ExportPlatform.Windows ? text.Replace("\n", "\r\n") : text);
    }

    /// <summary>The newest of the versions that native libraries ask for.</summary>
    static Version Newest(string folder, string pattern, Func<byte[], Version> says) => Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories).Select(f => says(File.ReadAllBytes(f))).Max();

    /// <summary>Signs what has no signature: most of .NET's libraries have Microsoft's.</summary>
    void Sign(string part)
    {
        var bare = Directory.EnumerateFiles(part, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll" && !PortableExecutable.IsSigned(f)).Order(StringComparer.Ordinal).ToList();
        if (settings.Sign == null) { log("the program is not signed, so Windows warns players who download it (\"Sign\" in Docs/Export.md)"); return; }
        foreach (string file in bare)
        {
            Execute(settings.Sign.Replace("{file}", file));
            if (!PortableExecutable.IsSigned(file)) throw new InvalidDataException($"\"Sign\" ran, and {Path.GetFileName(file)} has no signature");
        }
        log($"signed: {bare.Count} files");
    }

    // ---------------------------------------------------------------- the record of it
    sealed record FileEntry(string Path, long Size, string Sha256);

    List<FileEntry> WriteManifest(string part, string program, string version)
    {
        var files = new List<FileEntry>();
        foreach (string file in Directory.GetFiles(part, "*", SearchOption.AllDirectories))
        {
            using var read = File.OpenRead(file);
            files.Add(new(Path.GetRelativePath(part, file).Replace('\\', '/'), read.Length, Convert.ToHexString(SHA256.HashData(read)).ToLowerInvariant()));
        }
        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        string engine = typeof(SceneSource).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        File.WriteAllText(Path.Combine(part, Manifest), JsonSerializer.Serialize(new { settings.Product, Version = version, Runtime, Program = program, Engine = engine, Files = files },
            new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return files;
    }

    void Place(string part, string to, List<(string Path, byte[] Data)> symbols)
    {
        if (Directory.Exists(to)) Directory.Delete(to, true);
        Directory.CreateDirectory(Path.GetDirectoryName(to));
        Directory.Move(part, to);
        if (symbols == null) return;
        // (those of an earlier export that this one has no more would be taken for its own)
        if (Directory.Exists(to + "-symbols"))
            foreach (string old in Directory.GetFiles(to + "-symbols", "*.pdb", SearchOption.AllDirectories)) File.Delete(old);
        foreach (var (path, data) in symbols)
        {
            string file = Path.Combine(to + "-symbols", path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllBytes(file, data);
        }
        log($"{symbols.Count} files of debug symbols: {to}-symbols");
    }

    void Report(List<FileEntry> files)
    {
        string inside = Folder.Length > 0 ? Folder + "/" : "", content = inside + settings.ContentFolder.Replace('\\', '/').Trim('/') + "/";
        string Of(string path)
        {
            // (inside an .app)
            int inner = path.IndexOf("/Contents/Resources/", StringComparison.Ordinal);
            if (inner > 0) path = path[(inner + "/Contents/Resources/".Length)..];
            if (!path.StartsWith(content, StringComparison.OrdinalIgnoreCase)) return path.StartsWith(inside + NoticeGathering.Folder + "/") ? inside + NoticeGathering.Folder + "/" : "programs and libraries";
            int slash = path.IndexOf('/', content.Length);
            return slash < 0 ? content : path[..(slash + 1)];
        }
        log("size:");
        foreach (var group in files.GroupBy(f => Of(f.Path)).OrderByDescending(g => g.Sum(f => f.Size))) log($"  {Size(group.Sum(f => f.Size)),10}  {group.Key} ({group.Count()} files)");
        log("largest files:");
        foreach (var file in files.OrderByDescending(f => f.Size).Take(8)) log($"  {Size(file.Size),10}  {file.Path}");
    }

    static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.00} GB" : bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.0} MB" : $"{bytes / 1024.0:0.0} KB";

    string Zip(string folder, string executable, string version)
    {
        string archive = Path.Combine(Path.GetDirectoryName(folder), $"{executable}-{version}-{Runtime}.zip");
        File.Delete(archive);
        // (one folder in it, so that unpacking it anywhere makes no mess)
        ZipFile.CreateFromDirectory(folder, archive, CompressionLevel.Optimal, includeBaseDirectory: true);
        log($"packed: {archive} ({Size(new FileInfo(archive).Length)})");
        return archive;
    }

    /// <summary>A .tar.gz: unlike a zip made on Windows it says which files may be started.</summary>
    string Tar(string folder, string executable, string version)
    {
        string archive = Path.Combine(Path.GetDirectoryName(folder), $"{executable}-{version}-{Runtime}.tar.gz"), top = Path.GetFileName(folder);
        using (var tar = new TarWriter(new GZipStream(File.Create(archive), CompressionLevel.Optimal), TarEntryFormat.Pax))
            foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                string path = Path.GetRelativePath(folder, file).Replace('\\', '/');
                using var data = File.OpenRead(file);
                var entry = new PaxTarEntry(TarEntryType.RegularFile, $"{top}/{path}") { DataStream = data, ModificationTime = File.GetLastWriteTimeUtc(file), Mode = (UnixFileMode)Convert.ToInt32(Starts(data) ? "755" : "644", 8) };
                tar.WriteEntry(entry);
            }
        log($"packed: {archive} ({Size(new FileInfo(archive).Length)})");
        return archive;

        // (a program or library of the system, or a script)
        static bool Starts(FileStream data)
        {
            Span<byte> head = stackalloc byte[4];
            int read = data.ReadAtLeast(head, 4, throwOnEndOfStream: false);
            data.Position = 0;
            return read == 4 && (head.SequenceEqual("\x7f"u8 + "ELF"u8) || NativeFiles.IsMachO(head)) || read >= 2 && head[..2].SequenceEqual("#!"u8);
        }
    }

    /// <summary>Runs a program to its end and gives its lines, those of its errors too.</summary>
    static int Run(ProcessStartInfo start, Action<string> line)
    {
        start.RedirectStandardOutput = start.RedirectStandardError = start.RedirectStandardInput = true;
        start.CreateNoWindow = true;
        // (this may itself be run by a build, whose settings are not the game's)
        foreach (string name in new[] { "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly" }) start.Environment.Remove(name);
        start.Environment["DOTNET_NOLOGO"] = "1";
        using var process = new Process { StartInfo = start };
        var gate = new Lock();
        void Take(object sender, DataReceivedEventArgs e) { if (e.Data != null) lock (gate) line(e.Data); }
        process.OutputDataReceived += Take; process.ErrorDataReceived += Take;
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        process.WaitForExit();
        return process.ExitCode;
    }
}
