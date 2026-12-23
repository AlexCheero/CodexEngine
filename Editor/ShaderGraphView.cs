using CodexEngine.Rendering;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.ShaderGraphs;
using CodexEngine.Tools;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The project's shader graphs, in place of the prefabs: the files and the open one's parameters at the left, its nodes in the middle
/// (ShaderGraphCanvas.cs), the material it makes and what is selected at the right. The effect is compiled by another process of this
/// program, a moment after the last change, so that neither its time nor a crash of the compiler's is the window's.
/// </summary>
public sealed partial class ShaderGraphView : IDisposable
{
    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly AssetPictures pictures;
    readonly MaterialPicture picture;
    readonly Action<string, bool> say;
    /// <summary>Told of a file written or taken away, from the content folder.</summary>
    readonly Action<string> saved, openMaterial;
    readonly Dictionary<string, ShaderGraphDocument> open = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Graphs that are not open, for the ports of those used as nodes; null: cannot be read.</summary>
    readonly Dictionary<string, ShaderGraphFile> others = new(StringComparer.OrdinalIgnoreCase);
    ShaderGraphDocument document;
    string search = "", freshName = "", pickSearch = "", asked, mesh = "#sphere", parameterName = "";
    /// <summary>The parameter shown at the right, by its name; null: what is selected on the canvas.</summary>
    string parameter;
    bool turning, coded, reloadAsked;

    /// <summary>One compilation: a source of ours and where its effect goes.</summary>
    /// <param name="Effect">From the content folder; null: only for the picture here.</param>
    sealed record Job(string Graph, bool Wrapped, GeneratedShader Shader, string Source, string Target, string Effect);

    readonly Queue<Job> jobs = new();
    Job job;
    ProjectCommand command;
    /// <summary>All graphs being built by one command, and not one <see cref="job"/>.</summary>
    ProjectCommand all;

    GeneratedShader shader;
    /// <summary>What is wrong: found here as the graph changes, and by the compiler when it was last asked.</summary>
    readonly List<GraphProblem> problems = [];
    string shape, builtShape, triedShape;
    int seen = -1;
    float wait;
    const string ShownAs = "#graph" + MaterialFile.Extension;

    public string Title => document == null ? "no graph" : document.Name + (document.Dirty ? " *" : "");
    /// <summary>The picture is not yet of the graph as it is.</summary>
    public bool Loading => picture.Materials.Waiting > 0 || command != null || shader?.Text != null && picture.Materials.Supported && shape != builtShape && shape != triedShape;

    public ShaderGraphView(GraphicsDevice gpu, EditorProject project, EditorUi ui, EditorView view, MeshCache meshes, AssetPictures pictures, Action<string, bool> say, Action<string> saved, Action<string> openMaterial, string first)
    {
        this.project = project; this.ui = ui; this.view = view; this.pictures = pictures; this.say = say; this.saved = saved; this.openMaterial = openMaterial;
        picture = new MaterialPicture(gpu, view, meshes, project.Content);
        if (!picture.Materials.Supported) say("this graphics device cannot draw by materials: graphs can be edited and built, not seen", true);
        int taken = 0;
        if (Directory.Exists(project.UnsavedGraphs))
            foreach (string file in Directory.GetFiles(project.UnsavedGraphs, "*" + ShaderGraphFile.Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                string name = Path.GetRelativePath(project.UnsavedGraphs, file).Replace('\\', '/');
                Try(() => { document = open[name] = new ShaderGraphDocument(project.Content, name, File.ReadAllText(file)); taken++; });
            }
        if (taken > 0) say($"took up {taken} graphs left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", true);
        if (first != null && !first.EndsWith(ShaderGraphFile.Extension, StringComparison.OrdinalIgnoreCase)) first += ShaderGraphFile.Extension;
        if (first != null && !File.Exists(Path.Combine(project.Content, first)) && !open.ContainsKey(first)) { say($"no graph {first}", true); first = null; }
        first ??= document?.Name ?? Names.FirstOrDefault();
        if (first != null) Open(first);
        Frame();
    }

    string[] Names => project.Assets(ShaderGraphFile.Extension);
    static string Short(string name) => name.EndsWith(ShaderGraphFile.Extension, StringComparison.OrdinalIgnoreCase) ? name[..^ShaderGraphFile.Extension.Length] : name;

    /// <summary>A graph's text as it stands here, or its file's.</summary>
    string TextOf(string name) => open.TryGetValue(name.Replace('\\', '/'), out var d) ? d.Text : File.ReadAllText(Path.Combine(project.Content, name));

    /// <summary>A graph by its file, for its ports; null when it cannot be read.</summary>
    ShaderGraphFile GraphOf(string name)
    {
        name = name.Replace('\\', '/');
        if (open.TryGetValue(name, out var d)) return d.File;
        if (others.TryGetValue(name, out var known)) return known;
        try { return others[name] = name.Length == 0 ? null : ShaderGraphFile.Load(Path.Combine(project.Content, name)); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return others[name] = null; }
    }

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        { say(e.Message, true); return false; }
    }

    public void Open(string name)
    {
        name = name.Replace('\\', '/');
        Try(() =>
        {
            document?.Settle();
            if (!open.TryGetValue(name, out var d)) open[name] = d = new ShaderGraphDocument(project.Content, name);
            document = d;
            asked = null; parameter = null; reloadAsked = false; seen = -1;
            Forget();
        });
    }

    /// <summary>The mesh in the picture, all of it.</summary>
    public void Frame() => view.Frame((new N.Vector3(0, mesh == "#plane" ? 0 : .5f, 0), mesh == "#plane" ? 1.2f : .75f));

    /// <summary>Files of the content folder changed.</summary>
    public void Reimported(IReadOnlyList<string> files)
    {
        picture.Forget(files);
        others.Clear(); seen = -1;
        foreach (string file in files) if (open.TryGetValue(file, out var its) && !its.Dirty && File.Exists(its.Path)) Try(its.Reload);
    }

    // ---------------------------------------------------------------- the picture and the compiler
    /// <summary>The picture into the view's area; the view has begun.</summary>
    public void Scene(float dt)
    {
        view.Grid(2);
        picture.Draw(mesh, builtShape != null ? ShownAs : "", dt);
        if (document != null && shader?.Text != null && shape != builtShape) view.Corner(command != null ? "compiling ..." : shape == triedShape ? "as it last compiled" : "changed");
    }

    /// <summary>Makes the source of the graph as it is, and has it compiled once nothing has changed for a moment.</summary>
    public void Update(float dt)
    {
        int now = 0;
        foreach (var d in open.Values) now = now * 31 + d.Revision;
        if (document != null && now != seen) { seen = now; Generate(); }
        if (command is { Running: false }) Done();
        if (all is { Running: false }) DoneAll();
        if (command == null && all == null && jobs.TryDequeue(out var next)) Start(next);
        if (wait <= 0 || (wait -= dt) > 0 || document == null) return;
        // (a drag is not over, or the last one is still being compiled)
        if (ui.Holding || command != null || all != null) { wait = .1f; return; }
        if (shader?.Text == null || shape == builtShape || shape == triedShape || !picture.Materials.Supported) return;
        string folder = Path.Combine(project.GraphSources, ".shown");
        Start(new(document.Name, document.File.Kind == ShaderGraphKind.Subgraph, shader, Path.Combine(folder, "shown.slang"), Path.Combine(folder, "shown.cfx"), null));
    }

    void Generate()
    {
        bool wrapped = document.File.Kind == ShaderGraphKind.Subgraph;
        problems.Clear();
        shader = ShaderGraphWriter.Write(wrapped ? ShaderGraphWriter.Shown(document.File, document.Name) : document.File, document.Name, TextOf);
        foreach (var problem in shader.Problems) problems.Add(Mine(problem, wrapped));
        shape = shader.Shape;
        if (shader.Text == null) return;
        if (shape == builtShape) { Dress(); return; }
        if (shape != triedShape) wait = .6f;
    }

    /// <summary>A subgraph is looked at as the first node of a graph made for it: what is wrong there is wrong here.</summary>
    static GraphProblem Mine(GraphProblem problem, bool wrapped) => !wrapped ? problem : problem with { Node = problem.Node.StartsWith("1/") ? problem.Node[2..] : "" };

    /// <summary>The material the picture shows, with the parameters as the graph has them: they need no compiler.</summary>
    void Dress() => Try(() => picture.Materials.Set(ShownAs, shader.MakeMaterial("graph", Path.Combine(project.GraphSources, ".shown", "shown.cfx").Replace('\\', '/')).ToText()));

    /// <summary>This program, to be started again with other words.</summary>
    static string Self(string words)
    {
        string program = Environment.ProcessPath, its = Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? $"\"{Environment.GetCommandLineArgs()[0]}\" " : "";
        return $"\"{program}\" {its}{words}";
    }

    void Start(Job next)
    {
        if (next.Effect == null) triedShape = next.Shader.Shape;
        if (!Try(() =>
        {
            PrefabFile.SaveText(next.Source, next.Shader.Text);
            command = ProjectCommand.Start(Self($"--compile-effect \"{next.Source}\" --out \"{next.Target}\""), project.Root, read: true);
        })) return;
        job = next;
    }

    void Done()
    {
        var (its, ended) = (job, command);
        job = null; command = null;
        bool well = ended.Succeeded;
        string said = string.Join('\n', ended.Lines);
        int code = ended.ExitCode;
        ended.Dispose();
        bool here = document?.Name == its.Graph;
        if (!well)
        {
            var errors = its.Shader.ReadErrors(said.Trim().Length > 0 ? said : $"the compiler ended with {code} and said nothing", its.Source).ConvertAll(p => Mine(p, its.Wrapped));
            // (those of a graph that has changed since are of nodes that may be gone)
            if (here && shader?.Shape == its.Shader.Shape) foreach (var error in errors) if (!problems.Contains(error)) problems.Add(error);
            if (its.Effect != null) say($"{its.Effect} was not built: {errors[0]}", true);
            return;
        }
        if (its.Effect != null)
        {
            // (what the source is told by, for the next build by command)
            saved(its.Effect);
            say($"built {its.Effect}", false);
            return;
        }
        builtShape = its.Shader.Shape;
        picture.Materials.Reload(its.Target.Replace('\\', '/'));
        if (here && shape == builtShape) Dress();
        else if (shader?.Text != null && shape != builtShape) wait = .1f;
    }

    /// <summary>Puts the effects of a graph as it is saved in line to be compiled into the content folder.</summary>
    bool Build(string name, ShaderGraphFile file)
    {
        foreach (bool skinned in file.Skinned ? new[] { false, true } : [false])
        {
            var made = ShaderGraphWriter.Write(file, name, f => File.ReadAllText(Path.Combine(project.Content, f)), skinned);
            if (made.Text == null) { say($"{GraphBuilder.EffectOf(name)} is not built: {made.Problems[0]}", true); return false; }
            string effect = GraphBuilder.EffectOf(name, skinned);
            jobs.Enqueue(new(name, false, made, Path.Combine(project.GraphSources, Path.ChangeExtension(effect, ".slang")), Path.Combine(project.Content, effect), effect));
        }
        return true;
    }

    void BuildAll()
    {
        if (all != null) return;
        Try(() => all = ProjectCommand.Start(Self($"--build-graphs --project \"{project.Root}\""), project.Root, read: true));
        if (all != null) say("building the graphs that are not built as they are saved ...", false);
    }

    void DoneAll()
    {
        var lines = all.Lines;
        bool well = all.Succeeded;
        all.Dispose(); all = null;
        foreach (string line in lines) Console.WriteLine("editor: " + line);
        int built = 0;
        foreach (string line in lines)
        {
            int arrow = line.IndexOf(" -> ", StringComparison.Ordinal), end = line.LastIndexOf(" (", StringComparison.Ordinal);
            if (arrow < 0 || end < arrow) continue;
            built++; saved(line[(arrow + 4)..end]);
        }
        say(well ? $"built {built} effects; the others were as their graphs are" : lines.FirstOrDefault(l => l.Contains("error:")) ?? "not all graphs were built", !well);
    }

    /// <summary>The left button held in the picture turns the sun.</summary>
    public void Turn(EditorInput input, bool inView)
    {
        if (inView && input.LeftPressed) turning = true;
        if (!input.LeftDown) turning = false;
        if (!turning) return;
        picture.Turn = MathF.IEEERemainder(picture.Turn + (input.Mouse.X - input.LastMouse.X) * .008f, MathF.Tau);
        picture.Height = Math.Clamp(picture.Height + (input.Mouse.Y - input.LastMouse.Y) * .008f, -.2f, MathF.PI / 2);
    }

    /// <summary>A change is one step of undo once the hand lets go.</summary>
    public void Settle() => document?.Settle();

    // ---------------------------------------------------------------- files
    void Save() => Try(() =>
    {
        document.Save();
        Drop(document.Name);
        project.AssetsChanged(ShaderGraphFile.Extension);
        others.Clear();
        saved(document.Name);
        say($"saved {document.Path}", false);
        if (document.File.Kind == ShaderGraphKind.Material) { Build(document.Name, document.File); return; }
        // Those that have it as a node, by what is on disk.
        int users = 0;
        foreach (string name in Names)
            Try(() =>
            {
                var file = ShaderGraphFile.Load(Path.Combine(project.Content, name));
                if (file.Kind == ShaderGraphKind.Material && Uses(file, document.Name, []) && Build(name, file)) users++;
            });
        if (users > 0) say($"saved {document.Path}; the {users} graphs that use it are built anew", false);
    });

    bool Uses(ShaderGraphFile file, string name, HashSet<string> been)
    {
        foreach (var node in file.Nodes)
        {
            if (node.Kind != "Subgraph") continue;
            string its = node.Setting("Graph").Replace('\\', '/');
            if (its.Equals(name, StringComparison.OrdinalIgnoreCase) || been.Add(its) && GraphOf(its) is { } inner && Uses(inner, name, been)) return true;
        }
        return false;
    }

    string UnsavedOf(string name) => Path.Combine(project.UnsavedGraphs, name);
    void Drop(string name) { if (File.Exists(UnsavedOf(name))) File.Delete(UnsavedOf(name)); }

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    public void KeepUnsaved()
    {
        foreach (var d in open.Values)
            Try(() => { if (d.Pending() is { } text) PrefabFile.SaveText(UnsavedOf(d.Name), text); else Drop(d.Name); });
    }

    /// <summary>The file typed for something that is to be made, or null with the reason said.</summary>
    string TypedName(string guess, string button, string ending)
    {
        const string Ask = "type its name first, with folders from the content folder: Shaders/lava";
        if (freshName.Trim().Length == 0)
        {
            freshName = guess;
            say(guess.Length > 0 ? $"its new name is in the box under the search: change it, then {button} again" : Ask, false);
            return null;
        }
        string typed = freshName.Trim();
        if (typed.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) typed = typed[..^ending.Length];
        if (PrefabFiles.KeyOf(typed) is not { } key) { say(Ask, true); return null; }
        string name = key + ending;
        if (open.ContainsKey(name) || File.Exists(Path.Combine(project.Content, name))) { say($"{name} is there already", true); return null; }
        freshName = "";
        return name;
    }

    void Begin(string name, string text, string what) => Try(() =>
    {
        open[name] = new ShaderGraphDocument(project.Content, name, text);
        Open(name);
        say($"{name}: {what}, written with SAVE", false);
    });

    void MakeMaterial()
    {
        if (document.File.Kind == ShaderGraphKind.Subgraph) { say("a subgraph is a node for other graphs: a material is made of one of those", true); return; }
        if (!File.Exists(document.Path) || document.Dirty) { say("SAVE the graph first: the material names the effect it is built to", true); return; }
        if (shader?.Text == null) { say("something is wrong with the graph: it is said under the nodes", true); return; }
        if (TypedName("Materials/" + Path.GetFileName(Short(document.Name)), "MAKE MATERIAL", MaterialFile.Extension) is not { } name) return;
        Try(() =>
        {
            shader.MakeMaterial(Path.GetFileName(name)[..^MaterialFile.Extension.Length], GraphBuilder.EffectOf(document.Name)).Save(Path.Combine(project.Content, name));
            project.AssetsChanged(MaterialFile.Extension);
            saved(name);
            openMaterial(name);
            say($"{name}: written, with this graph's effect and parameters", false);
        });
    }

    void Delete()
    {
        string name = document.Name, effect = GraphBuilder.EffectOf(name);
        if (asked != name)
        {
            var users = new List<string>();
            foreach (string file in Names) if (file != name && GraphOf(file) is { } graph && Uses(graph, name, [])) users.Add(file);
            foreach (string file in project.Assets(MaterialFile.Extension)) Try(() => { if (File.ReadAllText(Path.Combine(project.Content, file)).Contains(effect, StringComparison.OrdinalIgnoreCase)) users.Add(file); });
            if (users.Count > 0) { say($"not deleted, {users.Count} files use it: {string.Join(", ", users)}", true); return; }
            asked = name;
            say($"DELETE again to delete {name} and the effect made of it{(document.Dirty ? ", unsaved changes too" : "")}", true);
            return;
        }
        Try(() =>
        {
            asked = null;
            foreach (string file in new[] { name, effect, GraphBuilder.EffectOf(name, true) })
            {
                string path = Path.Combine(project.Content, file), kept = Path.Combine(project.Deleted, "Graphs", file);
                if (!File.Exists(path)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(kept));
                File.Move(path, kept, true);
            }
            open.Remove(name); Drop(name); others.Clear();
            document = null; shader = null; problems.Clear();
            project.ForgetAssets();
            saved(name);
            if (Names.Length > 0) Open(Names[0]);
            say($"deleted {name}; its files are in {project.Deleted}", false);
        });
    }

    // ---------------------------------------------------------------- the panels
    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("top graphs", at, EditorUi.Edge);
        ui.Columns(13);
        bool any = document != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {document.Path} and builds its effect (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", reloadAsked, "Reads the file again (undo brings the changes back)", enabled: any)) Try(document.Reload);
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Try(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Try(document.Redo);
        if (ui.Button("ADD", menu != null, "A node (A, or drag a link to an empty place)", enabled: any)) OpenMenu(null);
        if (ui.Button("COMMENT", help: "A titled frame round what is selected (C)", enabled: any)) AddComment();
        if (ui.Button("SLANG", coded, "The source the graph makes; click a line: the node it is of", enabled: any)) coded = !coded;
        if (ui.Button("BUILD ALL", all != null, "Builds every graph of the project that is not built as it is saved")) BuildAll();
        if (ui.Button("MATERIAL", help: "MAKE MATERIAL: writes a material with this graph's effect and parameters, by the name in the box", enabled: any)) MakeMaterial();
        foreach (string shape in PreviewShapes.Names)
            if (ui.Button(shape.ToUpperInvariant(), mesh == "#" + shape, "Shows it on this")) { mesh = "#" + shape; Frame(); }
        if (ui.Button("LAMP", picture.Lamp, "A white lamp near the camera (K)")) picture.Lamp = !picture.Lamp;
        ui.EndPanel();
    }

    /// <param name="right">What is left at the right under the picture.</param>
    public void Draw(Rectangle left, Rectangle middle, Rectangle right, EditorInput input)
    {
        int list = left.Height / 2;
        List(new Rectangle(left.X, left.Y, left.Width, list));
        Parameters(new Rectangle(left.X, left.Y + list, left.Width, left.Height - list));
        if (document == null) { ui.BeginPanel("graph none", middle, EditorUi.Edge); ui.Paragraph("No graph is open: NEW makes one by the name typed at the left."); ui.EndPanel(); ui.BeginPanel("graph fields", right); ui.EndPanel(); return; }
        int foot = problems.Count == 0 ? 0 : Math.Min(problems.Count, 6) * ui.Row + 12;
        var nodes = new Rectangle(middle.X, middle.Y, middle.Width, middle.Height - foot);
        if (coded) Source(nodes); else Canvas(nodes, input);
        if (foot > 0)
        {
            ui.BeginPanel("graph problems", new Rectangle(middle.X, nodes.Bottom, middle.Width, foot));
            foreach (var problem in problems.ToArray()) if (ui.Entry(problem.ToString(), problem.Id != 0 && selected.Contains(problem.Id), EditorUi.Red, help: problem.ToString())) Show(problem);
            ui.EndPanel();
        }
        ui.BeginPanel("graph fields", right);
        if (document != null) Try(Fields);
        ui.EndPanel();
        // (last: over all of it)
        Menu(nodes, input);
    }

    void Show(GraphProblem problem)
    {
        if (problem.Node.StartsWith('@')) { parameter = problem.Node[1..]; return; }
        if (document.File.Node(problem.Id) == null) return;
        Select(problem.Id); Center(problem.Id); coded = false;
    }

    void Source(Rectangle at)
    {
        ui.BeginPanel("graph source", at, EditorUi.Edge);
        if (shader?.Text == null) ui.Paragraph("There is none: what is wrong with the graph is said below.");
        else
        {
            var lines = shader.Text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (ui.SkipRow()) continue;
                var its = Mine(new(shader.NodeAt(i + 1), ""), document.File.Kind == ShaderGraphKind.Subgraph);
                if (ui.Entry(lines[i], its.Id != 0 && selected.Contains(its.Id), its.Node.Length > 0 ? EditorUi.Ink : EditorUi.Dim, (i + 1).ToString()) && its.Id != 0 && document.File.Node(its.Id) != null) Select(its.Id);
            }
        }
        ui.EndPanel();
    }

    void List(Rectangle at)
    {
        int head = ui.Row * 4 + 10;
        ui.BeginPanel("graph search", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label("SHADER GRAPHS", EditorUi.Ink);
        ui.Text("graph search", ref search, "search, * unsaved");
        ui.Text("graph new", ref freshName, "Folder/name, for the buttons below");
        ui.Columns(4);
        if (ui.Button("NEW", help: "Makes a material's graph by the name above") && TypedName("", "NEW", ShaderGraphFile.Extension) is { } name) Begin(name, null, "new");
        if (ui.Button("SUBGRAPH", help: "Makes a graph that is a node for others, by the name above") && TypedName("", "SUBGRAPH", ShaderGraphFile.Extension) is { } sub) Begin(sub, ShaderGraphFile.New(ShaderGraphKind.Subgraph).ToText(), "a new subgraph");
        if (ui.Button("COPY", help: "Makes a copy of the open graph by the name above", enabled: document != null) && TypedName(Short(document.Name) + "_copy", "COPY", ShaderGraphFile.Extension) is { } copy) Begin(copy, document.Text, "a copy");
        if (ui.Button("DELETE", document != null && asked == document.Name, "Deletes the open graph and its effect, when no file uses it", enabled: document != null)) Delete();
        ui.EndPanel();
        ui.BeginPanel("graphs", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        bool Dirty(string key) => open.TryGetValue(key + ShaderGraphFile.Extension, out var d) && d.Dirty;
        var chosen = EntityEditor.List(ui, Names.Concat(open.Keys).Select(Short), search.Trim(), document == null ? null : Short(document.Name), Dirty);
        if (Names.Length + open.Count == 0) ui.Label("none yet in " + project.Content);
        ui.EndPanel();
        if (chosen != null && chosen + ShaderGraphFile.Extension != document?.Name) Open(chosen + ShaderGraphFile.Extension);
    }

    static readonly (char, string)[] adds = [('+', "Adds one, a number: its type is at the right")];

    void Parameters(Rectangle at)
    {
        ui.BeginPanel("graph parameters", at);
        if (document != null)
        {
            var file = document.File;
            bool inner = file.Kind == ShaderGraphKind.Subgraph;
            if (ui.Section(inner ? "INPUTS" : "PARAMETERS", null, inner ? "What the node this graph becomes is given" : "What a material sets", adds, out char sign))
            {
                foreach (var p in file.Parameters.ToArray())
                    if (ui.Entry(p.Name, parameter == p.Name, shader?.Parameters.Contains(p) == true || inner ? InkOf(p.Type) : EditorUi.Dim, p.Type.ToString(), help: p.Tooltip ?? (inner || shader?.Parameters.Contains(p) == true ? null : "Nothing uses it: the effect will not have it"))) { parameter = p.Name; parameterName = p.Name; }
                if (file.Parameters.Count == 0) ui.Label("none: + adds one");
            }
            if (sign == '+') { parameter = parameterName = document.AddParameter(GraphType.Float).Name; }
        }
        ui.EndPanel();
    }

    public void Dispose() { command?.Stop(); command?.Dispose(); all?.Stop(); all?.Dispose(); picture.Dispose(); }
}
