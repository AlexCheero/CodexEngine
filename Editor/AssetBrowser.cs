using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using CodexEngine.Import;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using Foundry.Content;
using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

enum AssetKind { Mesh, Texture, Material, Graph, Prefab, Particles, Sound, Motion, Other, Source }

/// <summary>
/// The project's files in place of its prefabs: the folders on the left, what is in them in the middle, the chosen one on the right
/// with the settings it is imported with. It also imports: where the project names Sources, everything out of date when the editor
/// starts and then what changes, whichever view is shown.
/// </summary>
public sealed class AssetBrowser : IDisposable
{
    /// <summary>A file, named from the content folder, or for a source from the project's.</summary>
    sealed record Asset(string Path, string Full, AssetKind Kind)
    {
        public string Name => Path[(Path.LastIndexOf('/') + 1)..];
        public string Folder => Path.LastIndexOf('/') is >= 0 and var cut ? Path[..cut] : "";
    }
    sealed class Folder { public string Path, Name; public int Count; public readonly SortedDictionary<string, Folder> Inside = new(StringComparer.OrdinalIgnoreCase); }

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly Action<string, bool> say;
    readonly Action<string> openPrefab, openParticles, openAnimation, openMaterial, openGraph;
    readonly Action<string, string> place;
    readonly AssetPictures pictures;
    readonly ImportProject imports;
    readonly ImporterRegistry registry = new();
    readonly ImportService service;

    // What is there, listed on a thread since a content folder can hold tens of thousands.
    Asset[] all = [], shown = [];
    Folder content = new() { Path = "", Name = "" }, sources = new() { Path = "", Name = "" };
    volatile Asset[] listed;
    volatile bool listing;
    bool again;
    readonly HashSet<string> opened = new(StringComparer.OrdinalIgnoreCase);
    string at = "", search = "";
    AssetKind? only;
    Asset chosen;
    string[] facts = [];
    long clickedAt;

    // The imports: which source each file is of, and what is wrong now.
    readonly Dictionary<string, string> sourceOf = new(StringComparer.OrdinalIgnoreCase);
    ImportManifest manifest = new();
    readonly SortedDictionary<string, ImportResult> results = new(StringComparer.Ordinal);
    int done;

    // The settings being edited: the chosen source's own file, and what it comes to with those of its folders.
    string source;
    JsonObject own;
    ImportSettings effective;
    string settingsError;
    bool changed;

    /// <summary>Files of the content (from its folder) that an import wrote anew or took away.</summary>
    public event Action<IReadOnlyList<string>> Changed;
    /// <summary>The files or the pictures in sight are not all there yet.</summary>
    public bool Loading => listing || listed != null || pictures.Waiting;
    public string Title => chosen?.Path ?? "assets";

    /// <param name="importing">False: nothing is imported (a picture is being taken).</param>
    /// <param name="place">Puts a prefab (the first) or a mesh (the second) into what is being edited.</param>
    public AssetBrowser(EditorProject project, EditorUi ui, AssetPictures pictures, bool importing, Action<string, bool> say, Action<string> openPrefab, Action<string> openParticles, Action<string> openAnimation, Action<string> openMaterial, Action<string> openGraph, Action<string, string> place)
    {
        this.project = project; this.ui = ui; this.pictures = pictures; this.say = say; this.openPrefab = openPrefab; this.openParticles = openParticles; this.openAnimation = openAnimation; this.openMaterial = openMaterial; this.openGraph = openGraph; this.place = place;
        try
        {
            imports = ImportProject.Load(project.Root);
            foreach (var assembly in imports.LoadAssemblies(dll => say($"{dll} is not built, so its importers are not used", true))) registry.Register(assembly);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or BadImageFormatException) { say("imports: " + e.Message, true); imports = null; }
        if (imports?.Sources.Length > 0)
        {
            ReadManifest();
            service = new ImportService(imports, registry, watching: importing);
            service.Imported += r =>
            {
                results[r.Source] = r; done++;
                if (r.State == ImportState.Failed) say($"{r.Source}: {r.Error.Split('\n')[0]}", true);
            };
            service.Failed += error => say("import: " + error, true);
            service.Finished += Finished;
            if (importing) service.Request(new ImportOptions());
        }
        List();
    }

    void Finished(ImportReport report)
    {
        // (one that is up to date again has nothing wrong any more)
        foreach (var r in report.Results) if (r.State == ImportState.UpToDate) results.Remove(r.Source);
        ReadManifest();
        int failed = report.Count(ImportState.Failed), made = report.Count(ImportState.Imported);
        if (failed + made > 0) say($"imported {made} sources{(failed > 0 ? $", {failed} failed: they are listed under ASSETS (B)" : "")}", failed > 0);
        done = 0;
        if (report.Changed.Count == 0) return;
        foreach (string path in report.Changed) pictures.Forget(Path.GetFullPath(Path.Combine(project.Content, path)));
        // (a mesh's picture has its textures in it)
        if (report.Changed.Exists(p => p.EndsWith(".btex"))) pictures.Clear();
        project.ForgetAssets();
        List();
        if (chosen != null) Look(chosen);
        Changed?.Invoke(report.Changed);
    }

    void ReadManifest()
    {
        try { manifest = ImportManifest.Load(imports.Manifest); }
        catch (Exception e) when (e is IOException or InvalidDataException) { say(e.Message, true); return; }
        sourceOf.Clear();
        foreach (var (key, entry) in manifest.Assets) foreach (string output in entry.Outputs) sourceOf[output] = key;
    }

    /// <summary>Hands on what the imports did: each frame, whatever is shown.</summary>
    public void Update()
    {
        service?.Poll();
        if (listed is not { } files) return;
        listed = null;
        all = files;
        content = Tree(files.Where(a => a.Kind != AssetKind.Source)); sources = Tree(files.Where(a => a.Kind == AssetKind.Source));
        if (again) { again = false; List(); }
        Filter();
    }

    // ---------------------------------------------------------------- the files
    void List()
    {
        if (listing) { again = true; return; }
        listing = true;
        new Thread(() =>
        {
            var found = new List<Asset>();
            try
            {
                if (Directory.Exists(project.Content))
                    foreach (string file in Directory.EnumerateFiles(project.Content, "*", SearchOption.AllDirectories))
                        if (!file.EndsWith(".tmp")) found.Add(new(Path.GetRelativePath(project.Content, file).Replace('\\', '/'), Path.GetFullPath(file), KindOf(file)));
                foreach (string root in imports?.Sources ?? [])
                    if (Directory.Exists(root))
                        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                            if (!ImportSettingsReader.IsSettings(file) && registry.For(file) != null) found.Add(new(imports.KeyOf(file), Path.GetFullPath(file), AssetKind.Source));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("editor: " + e.Message); }
            found.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            listing = false;
            listed = found.ToArray();
        }) { IsBackground = true, Name = "asset list" }.Start();
    }

    /// <summary>The source an import made a file of the content folder from, or null.</summary>
    public string SourceOf(string path) => sourceOf.GetValueOrDefault(path);

    /// <summary>Lists the files anew: something wrote or took away one.</summary>
    public void LookAgain() { project.ForgetAssets(); pictures.ForgetPrefabs(); List(); }

    static AssetKind KindOf(string path)
    {
        if (path.EndsWith(PrefabFile.Extension, StringComparison.OrdinalIgnoreCase)) return AssetKind.Prefab;
        if (path.EndsWith(ParticleJson.Extension, StringComparison.OrdinalIgnoreCase)) return AssetKind.Particles;
        if (path.EndsWith(MaterialFile.Extension, StringComparison.OrdinalIgnoreCase)) return AssetKind.Material;
        if (path.EndsWith(Runtime.ShaderGraphs.ShaderGraphFile.Extension, StringComparison.OrdinalIgnoreCase)) return AssetKind.Graph;
        if (path.EndsWith(Runtime.Animation.AnimatorFile.Extension, StringComparison.OrdinalIgnoreCase)) return AssetKind.Motion;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".brm" or SkinnedModelFile.Extension => AssetKind.Mesh, ".btex" or ".png" or ".jpg" or ".tga" => AssetKind.Texture, ".wav" or ".ogg" => AssetKind.Sound,
            Runtime.Animation.AnimationSet.Extension => AssetKind.Motion, _ => AssetKind.Other
        };
    }

    static Folder Tree(IEnumerable<Asset> files)
    {
        var top = new Folder { Path = "", Name = "" };
        foreach (var file in files)
        {
            var to = top;
            to.Count++;
            string path = "";
            if (file.Folder.Length > 0)
                foreach (string part in file.Folder.Split('/'))
                {
                    path = path.Length == 0 ? part : path + "/" + part;
                    if (!to.Inside.TryGetValue(part, out var next)) to.Inside[part] = next = new Folder { Path = path, Name = part };
                    to = next;
                    to.Count++;
                }
        }
        return top;
    }

    /// <summary>What is below the folder, of the kind and with the words asked for. Sources show only when they are asked for.</summary>
    void Filter()
    {
        string words = search.Trim(), under = at + "/";
        shown = all.Where(a => (only == null ? a.Kind != AssetKind.Source : a.Kind == only)
            && (at.Length == 0 || a.Path.StartsWith(under, StringComparison.OrdinalIgnoreCase)) && (words.Length == 0 || a.Path.Contains(words, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    void Look(Asset asset)
    {
        chosen = asset;
        facts = Facts(asset).ToArray();
        string its = asset.Kind == AssetKind.Source ? asset.Path : sourceOf.GetValueOrDefault(asset.Path);
        // (settings half edited stay while the same source is looked at)
        if (its != source || !changed) Settings(its);
    }

    IEnumerable<string> Facts(Asset asset)
    {
        var lines = new List<string>();
        try
        {
            var info = new FileInfo(asset.Full);
            if (!info.Exists) return ["gone"];
            lines.Add(info.Length < 10240 ? $"{info.Length} bytes" : info.Length < 10 << 20 ? $"{info.Length / 1024} KB" : $"{info.Length >> 20} MB");
            if (asset.Kind == AssetKind.Material)
            {
                var material = MaterialFile.Load(project.Content, asset.Path);
                lines.Add($"{material.Shading.ToString().ToLowerInvariant()}, {material.Alpha.ToString().ToLowerInvariant()}{(material.Shader.Length > 0 ? ", by " + material.Shader : "")}");
                if (material.Parent.Length > 0) lines.Add("made from " + material.Parent);
                lines.AddRange(material.Maps.Select(m => "  " + m.Texture));
            }
            if (asset.Kind == AssetKind.Graph)
            {
                var graph = Runtime.ShaderGraphs.ShaderGraphFile.Load(asset.Full);
                lines.Add($"{(graph.Kind == Runtime.ShaderGraphs.ShaderGraphKind.Subgraph ? "a subgraph" : "a material's graph")}, {graph.Nodes.Count} nodes");
                lines.AddRange(graph.Parameters.Select(p => $"  {p.Name}, {p.Type}"));
            }
            switch (info.Extension.ToLowerInvariant())
            {
                case ".brm":
                    var (vertices, triangles, surfaces) = Geometry.ReadHead(asset.Full);
                    lines.Add($"{triangles} triangles, {vertices} vertices, {surfaces.Length} surfaces");
                    lines.AddRange(surfaces.Take(12).Select(s => $"  {(s.Texture.Length == 0 ? "no texture" : s.Texture)}{(s.Cutoff > 0 ? ", cut out" : "")}"));
                    break;
                case ".btex":
                    using (var r = new BinaryReader(File.OpenRead(asset.Full)))
                    {
                        int w = r.ReadInt32(), h = r.ReadInt32(), format = r.ReadInt32();
                        lines.Add($"{w} x {h}, {format switch { 0 => "not compressed", 7 => "BC7", _ => "DXT" + format }}, {r.ReadInt32()} levels");
                    }
                    break;
                case Runtime.Animation.AnimationSet.Extension:
                    var set = Runtime.Animation.AnimationSet.Load(asset.Full);
                    lines.Add($"{set.Skeleton.Count} bones, {set.Clips.Count} clips");
                    lines.AddRange(set.Clips.Take(24).Select(c => $"  {c.Name}, {c.Duration.ToString("0.##", CultureInfo.InvariantCulture)} s{(c.Loop ? ", goes round" : "")}"));
                    break;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { lines.Add(e.Message); }
        return lines;
    }

    // ---------------------------------------------------------------- the panels
    public void TopBar(Rectangle place)
    {
        ui.BeginPanel("asset top", place, EditorUi.Edge);
        ui.Columns(5);
        bool any = service != null;
        if (ui.Button("IMPORT", help: any ? "Imports every source that is out of date" : "The project names no \"Sources\" in codex.project.json", enabled: any && !service.Busy)) service.Request(new ImportOptions());
        if (ui.Button("IMPORT ALL ANEW", help: "Imports every source, also those that are up to date", enabled: any && !service.Busy)) service.Request(new ImportOptions { Force = true });
        if (ui.Button("CLEAN", help: "Deletes the files of sources that are gone", enabled: any && !service.Busy)) service.Request(new ImportOptions { Clean = true });
        if (ui.Button("LOOK AGAIN", help: "Lists the files anew")) LookAgain();
        ui.Label(any && service.Busy ? $"importing: {done} done" : $"{shown.Length} shown");
        ui.EndPanel();
    }

    static readonly (string Label, AssetKind? Kind)[] Kinds =
        [("ALL", null), ("MESHES", AssetKind.Mesh), ("TEXTURES", AssetKind.Texture), ("MATERIALS", AssetKind.Material), ("GRAPHS", AssetKind.Graph), ("PREFABS", AssetKind.Prefab), ("PARTICLES", AssetKind.Particles),
        ("SOUNDS", AssetKind.Sound), ("MOTIONS", AssetKind.Motion), ("OTHERS", AssetKind.Other), ("SOURCES", AssetKind.Source)];

    public void Draw(Rectangle left, Rectangle middle, Rectangle right)
    {
        int head = ui.Row * 7 + 10;
        ui.BeginPanel("asset search", new Rectangle(left.X, left.Y, left.Width, head));
        if (ui.Text("asset search", ref search, "search")) Filter();
        for (int i = 0; i < Kinds.Length; i++)
        {
            if (i % 2 == 0) ui.Columns(2);
            if (!ui.Button(Kinds[i].Label, only == Kinds[i].Kind)) continue;
            // (sources have folders of their own)
            if ((only == AssetKind.Source) != (Kinds[i].Kind == AssetKind.Source)) at = "";
            only = Kinds[i].Kind;
            Filter();
        }
        ui.EndPanel();

        var bad = results.Values.Where(r => r.State == ImportState.Failed || r.Warnings.Count > 0).OrderBy(r => r.State != ImportState.Failed).ToArray();
        int low = bad.Length == 0 ? 0 : Math.Min(left.Height / 3, ui.Row * (bad.Length + 2));
        ui.BeginPanel("asset folders", new Rectangle(left.X, left.Y + head, left.Width, left.Height - head - low));
        string to = null;
        var top = only == AssetKind.Source ? sources : content;
        if (ui.Branch(only == AssetKind.Source ? "sources" : "content", 0, false, true, at.Length == 0, EditorUi.Ink, false, top.Count.ToString()).Pressed) to = "";
        foreach (var folder in top.Inside.Values) Rows(folder, 1);
        ui.EndPanel();
        if (to != null) { at = to; Filter(); }

        if (low > 0)
        {
            ui.BeginPanel("asset errors", new Rectangle(left.X, left.Bottom - low, left.Width, low));
            ui.Label("FROM THE IMPORTS", EditorUi.Amber);
            foreach (var r in bad)
                if (ui.Item(r.Source[(r.Source.LastIndexOf('/') + 1)..], source == r.Source, dot: r.State == ImportState.Failed ? EditorUi.Red : EditorUi.Amber, help: r.Error?.Split('\n')[0] ?? r.Warnings[0]))
                    Look(new Asset(r.Source, imports.PathOf(r.Source), AssetKind.Source));
            ui.EndPanel();
        }

        ui.BeginPanel("asset tiles " + at + only, new Rectangle(middle.X + 2, middle.Y, middle.Width - 4, middle.Height));
        if (shown.Length == 0) ui.Label(listing ? "looking" : all.Length == 0 ? "nothing in " + project.Content : "nothing here");
        int clicked = ui.Tiles(shown.Length, AssetPictures.Size, i =>
        {
            var a = shown[i];
            bool failed = a.Kind == AssetKind.Source && results.TryGetValue(a.Path, out var r) && r.State == ImportState.Failed;
            return new(pictures.Of(a.Full), a.Kind switch { AssetKind.Source or AssetKind.Other => Path.GetExtension(a.Name), AssetKind.Mesh => "bones", _ => a.Kind.ToString().ToLowerInvariant() },
                Path.GetFileNameWithoutExtension(a.Name), a == chosen, failed ? EditorUi.Red : null, a.Path);
        });
        ui.EndPanel();
        if (clicked >= 0)
        {
            bool twice = shown[clicked] == chosen && Environment.TickCount64 - clickedAt < 400;
            clickedAt = Environment.TickCount64;
            if (twice) Open(chosen); else Look(shown[clicked]);
        }

        ui.BeginPanel("asset", right);
        if (chosen == null) ui.Paragraph("Click a file. Twice: opens a prefab, an effect, a material, a graph or an animation, puts a mesh into the open prefab or scene.");
        else Details();
        ui.EndPanel();

        void Rows(Folder folder, int depth)
        {
            bool open = opened.Contains(folder.Path);
            var (pressed, toggled) = ui.Branch(folder.Name, depth, folder.Inside.Count > 0, open, folder.Path == at, EditorUi.Ink, false, folder.Count.ToString());
            if (pressed) to = folder.Path;
            if (toggled && !opened.Remove(folder.Path)) opened.Add(folder.Path);
            if (open) foreach (var inner in folder.Inside.Values) Rows(inner, depth + 1);
        }
    }

    string PrefabKey(Asset asset)
    {
        string key = Path.GetRelativePath(project.Prefabs.Folder, asset.Full).Replace('\\', '/');
        return key.StartsWith("../") ? null : key[..^PrefabFile.Extension.Length];
    }

    string ParticleKey(Asset asset)
    {
        string key = Path.GetRelativePath(project.Particles, asset.Full).Replace('\\', '/');
        return key.StartsWith("../") ? null : key[..^ParticleJson.Extension.Length];
    }

    void Open(Asset asset)
    {
        if (asset.Kind == AssetKind.Prefab && PrefabKey(asset) is { } prefab) openPrefab(prefab);
        else if (asset.Kind == AssetKind.Particles && ParticleKey(asset) is { } effect) openParticles(effect);
        else if (asset.Kind == AssetKind.Motion) openAnimation(asset.Path);
        else if (asset.Kind == AssetKind.Material) openMaterial(asset.Path);
        else if (asset.Kind == AssetKind.Graph) openGraph(asset.Path);
        else if (asset.Path.EndsWith(".brm", StringComparison.OrdinalIgnoreCase)) place(null, asset.Path);
    }

    void Details()
    {
        ui.Paragraph(chosen.Path, EditorUi.Ink);
        if (pictures.Of(chosen.Full) is { } picture) ui.Picture(picture, AssetPictures.Size * 3 / 2);
        foreach (string line in facts) ui.Label(line);
        bool prefab = chosen.Kind == AssetKind.Prefab && PrefabKey(chosen) != null, mesh = chosen.Path.EndsWith(".brm", StringComparison.OrdinalIgnoreCase) && chosen.Kind == AssetKind.Mesh;
        ui.Columns(2);
        if (ui.Button("OPEN", help: "In its own editor", enabled: prefab || chosen.Kind is AssetKind.Motion or AssetKind.Material or AssetKind.Graph || chosen.Kind == AssetKind.Particles && ParticleKey(chosen) != null)) Open(chosen);
        if (ui.Button("PLACE", help: "Puts it into the prefab or scene edited last", enabled: prefab || mesh)) place(prefab ? PrefabKey(chosen) : null, prefab ? null : chosen.Path);

        if (source == null) { if (service != null && chosen.Kind != AssetKind.Source) ui.Label("no import made it"); return; }
        ui.Space();
        ui.Label("IMPORTED FROM", EditorUi.Amber);
        ui.Paragraph(source, EditorUi.Ink);
        if (results.TryGetValue(source, out var last) && last.State == ImportState.Failed) foreach (string line in last.Error.Split('\n').Take(12)) ui.Paragraph(line.TrimEnd(), EditorUi.Red);
        foreach (string warning in last?.Warnings ?? (IReadOnlyList<string>)manifest.Assets.GetValueOrDefault(source)?.Warnings ?? []) ui.Paragraph(warning, EditorUi.Amber);
        if (settingsError != null) ui.Paragraph(settingsError, EditorUi.Red);
        if (registry.For(source) is not { } importer || service == null) return;
        ui.Columns(3);
        if (ui.Button(changed ? "APPLY *" : "APPLY", changed, $"Writes {Path.GetFileName(source)}{ImportSettingsReader.FileEnding} and imports again", enabled: changed && settingsError == null)) Apply();
        if (ui.Button("DROP", help: "Back to what the file says", enabled: changed)) Settings(source);
        if (ui.Button("IMPORT ANEW", help: "Imports this source also when it is up to date")) service.Request(new ImportOptions { Only = [imports.PathOf(source)], Force = true });
        if (effective == null) return;
        ui.Label("right click: as the folder has it");
        Word("Name", effective.Name ?? "", "the file's name"); Word("Folder", effective.Folder ?? "", "as the source's");
        if (ui.RightClickNext()) Unset(null, "Skip");
        if (ui.Toggle("Skip", effective.Skip, "Not imported", own.ContainsKey("Skip"))) Put(null, "Skip", !effective.Skip);
        foreach (string section in importer.Importer.Sections)
        {
            if (!ui.Section(section.ToUpperInvariant())) continue;
            if (section == "Texture") Fields(section, effective.Texture);
            else if (section == "Model") Fields(section, effective.Model);
            else ui.Paragraph($"the game's own importer reads it: write \"{section}\" into the file by hand");
        }

        void Word(string name, string value, string hint)
        {
            if (ui.RightClickNext()) { Unset(null, name); return; }
            ui.Columns(2);
            ui.Label(name, own.ContainsKey(name) ? EditorUi.Amber : null);
            if (ui.Text("import " + name, ref value, hint, clears: false)) if (value.Length == 0) Unset(null, name); else Put(null, name, value);
        }
    }

    /// <summary>A control for each setting of a part, by the type of its property.</summary>
    void Fields(string section, object settings)
    {
        foreach (var field in settings.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            string id = $"import {section}.{field.Name}";
            bool mine = own[section] is JsonObject its && its.ContainsKey(field.Name);
            if (ui.RightClickNext()) { Unset(section, field.Name); return; }
            var ink = mine ? EditorUi.Amber : (Color?)null;
            object value = field.GetValue(settings);
            switch (value)
            {
                case bool on:
                    if (ui.Toggle(field.Name, on, mark: mine)) Put(section, field.Name, !on);
                    break;
                case int or float:
                    float number = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                    bool whole = value is int;
                    if (ui.Number(id, field.Name, ref number, whole ? 1 : .01f, 0, 100000, whole ? "0" : "0.####", ink)) Put(section, field.Name, whole ? JsonValue.Create((int)number) : JsonValue.Create(number));
                    break;
                case Enum choice:
                    // (a click goes on to the next)
                    ui.Columns(2);
                    ui.Label(field.Name, ink);
                    var names = Enum.GetValues(field.PropertyType);
                    if (ui.Button(choice.ToString(), help: string.Join(", ", Enum.GetNames(field.PropertyType)))) Put(section, field.Name, names.GetValue((Array.IndexOf(names, choice) + 1) % names.Length).ToString());
                    break;
                case null or string or IEnumerable:
                    bool list = field.PropertyType == typeof(string[]);
                    string text = list ? string.Join(',', (string[])value ?? []) : (string)value ?? "";
                    ui.Columns(2);
                    ui.Label(field.Name, ink);
                    if (!ui.Text(id, ref text, list ? "one,two,wal*" : "", clears: false)) break;
                    if (text.Length == 0) Unset(section, field.Name);
                    else Put(section, field.Name, list ? new JsonArray(text.Split(',').Select(t => (JsonNode)t).ToArray()) : text);
                    break;
            }
            if (effective == null) return;
        }
    }

    // ---------------------------------------------------------------- the settings
    string SettingsFile => imports.PathOf(source) + ImportSettingsReader.FileEnding;

    void Settings(string its)
    {
        source = its; own = new(); effective = null; settingsError = null; changed = false;
        if (its == null || imports == null) return;
        try
        {
            if (File.Exists(SettingsFile))
                own = JsonNode.Parse(File.ReadAllText(SettingsFile), documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? throw new InvalidDataException("not an object");
            Merge();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { settingsError = $"{Path.GetFileName(SettingsFile)}: {e.Message}"; }
    }

    void Merge()
    {
        settingsError = null;
        try
        {
            string path = imports.PathOf(source);
            if (imports.SourceRootOf(path) is { } root) effective = new ImportSettingsReader(registry.Sections).For(path, root, own);
        }
        // (the last that made sense stays shown)
        catch (Exception e) when (e is IOException or InvalidDataException) { settingsError = e.Message; }
    }

    void Put(string section, string name, JsonNode value)
    {
        var to = own;
        if (section != null) { if (own[section] is not JsonObject inner) own[section] = inner = new JsonObject(); to = inner; }
        to[name] = value;
        changed = true;
        Merge();
    }

    void Unset(string section, string name)
    {
        if (section == null) changed |= own.Remove(name);
        else if (own[section] is JsonObject inner) { changed |= inner.Remove(name); if (inner.Count == 0) own.Remove(section); }
        Merge();
    }

    void Apply()
    {
        try
        {
            if (own.Count == 0) File.Delete(SettingsFile); else PrefabFile.SaveText(SettingsFile, ComponentJson.Text(own));
            changed = false;
            // (the watch sees it too; what is up to date by then is passed over)
            service.Request(new ImportOptions { Only = [imports.PathOf(source)] });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { say("not written: " + e.Message, true); }
    }

    public void Dispose() => service?.Dispose();
}
