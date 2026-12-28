using CodexEngine.Rendering;
using CodexEngine.Rendering.Procedural;
using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The project's animation, in place of the prefabs: its sets of clips and its state machines on the left, the body moving in the
/// middle over a timeline (a set) or over the machine's states and the lines between them, what is selected on the right. A machine
/// runs on the same <see cref="AnimatorRun"/> as in the game, its parameters set by hand. (Limb goals and looking are the game's to
/// give: they are edited here and not played.)
/// </summary>
public sealed partial class AnimationView : IDisposable
{
    /// <summary>How a set is looked at, kept beside the project and no part of the game's files.</summary>
    sealed class Look { public string Mesh { get; set; } }

    readonly GraphicsDevice gpu;
    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly Action<string, bool> say;
    readonly Dictionary<string, AnimationDocument> open = new(StringComparer.OrdinalIgnoreCase);
    AnimationDocument document;
    string search = "", freshKey = "", asked;

    // What plays.
    bool paused, placing = true, bones = true, names, mesh = true;
    float pace = 1, step;
    /// <summary>The clip's clock: past its length while it loops.</summary>
    float time;
    int clip, mark = -1, bone = -1;
    Pose pose, difference;
    N.Matrix4x4[] model = [];
    RigidMotion placed = RigidMotion.None;
    readonly List<(string Text, float Left)> heard = new();

    // The body's mesh.
    SkinnedMeshRenderer renderer;
    StaticMeshRenderer surfaces;
    SkinnedMeshRenderer.Part[] parts;
    int[] follows;
    Matrix[] skinned = [];
    /// <summary>The set the mesh was looked up for, and the mesh.</summary>
    string dressed, meshKey;

    ClipsDocument Clips => document as ClipsDocument;
    MachineDocument Machine => document as MachineDocument;
    AnimationClip Clip => Clips is { } d && clip >= 0 && clip < d.Set.Clips.Count ? d.Set.Clips[clip] : null;
    /// <summary>The set whose body is shown, and its key.</summary>
    AnimationSet Set => Clips?.Set ?? program?.Set;
    string SetKey => Clips?.Key ?? (program == null ? null : Machine.File.Set + AnimationSet.Extension);

    public string Title => document == null ? "no animation" : document.Key + (document.Dirty ? " *" : "");

    public AnimationView(GraphicsDevice gpu, EditorProject project, EditorUi ui, EditorView view, Action<string, bool> say, string first)
    {
        this.gpu = gpu; this.project = project; this.ui = ui; this.view = view; this.say = say;
        int taken = 0;
        if (Directory.Exists(project.UnsavedAnimations))
            foreach (var path in Directory.GetFiles(project.UnsavedAnimations, "*" + Waiting, SearchOption.AllDirectories))
                Try(() =>
                {
                    var key = Path.GetRelativePath(project.UnsavedAnimations, path).Replace('\\', '/')[..^Waiting.Length];
                    open[key] = Read(key, File.ReadAllText(path));
                    first ??= key;
                    taken++;
                });
        if (taken > 0) say($"took up {taken} animation files left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", true);
        var all = Files().ToList();
        if (first != null && !open.ContainsKey(first))
        {
            // (named with its ending or without)
            var found = all.Find(k => k.Equals(first, StringComparison.OrdinalIgnoreCase)) ?? all.Find(k => k.StartsWith(first + ".", StringComparison.OrdinalIgnoreCase));
            if (found == null) say($"no animation {first}", true);
            first = found;
        }
        first ??= all.FirstOrDefault();
        if (first != null) Open(first);
    }

    const string Waiting = ".unsaved";
    IEnumerable<string> Files() => project.Assets(AnimatorFile.Extension).Concat(project.Assets(AnimationSet.Extension));

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        { say(e.Message, true); return false; }
    }

    AnimationDocument Read(string key, string text = null) => key.EndsWith(AnimationSet.Extension, StringComparison.OrdinalIgnoreCase)
        ? new ClipsDocument(project.Content, key, text) : new MachineDocument(project.Content, key, text);

    public void Open(string key) => Try(() =>
    {
        Commit();
        document?.Settle();
        if (!open.TryGetValue(key, out var d)) open[key] = d = Read(key);
        Show(d);
    });

    void Show(AnimationDocument d)
    {
        document = d;
        asked = null; error = null;
        clip = 0; mark = bone = -1;
        Forget();
        Restart();
        if (Clips is { Unknown.Count: > 0 } c) say($"{c.Key}: notes on clips it no longer has ({string.Join(", ", c.Unknown)}): SAVE drops them", true);
        if (Machine != null) Rebuild();
        Pose();
        Frame();
    }

    /// <summary>The set of a machine: the open document's, with its changes.</summary>
    AnimationSet SetOf(string key)
    {
        if (key.Length == 0) throw new InvalidDataException("choose the set its clips are in (SET, on the right)");
        key += AnimationSet.Extension;
        if (!open.TryGetValue(key, out var d)) open[key] = d = Read(key);
        return ((ClipsDocument)d).Set;
    }

    /// <summary>Files of the content (from its folder) were written anew, by an import.</summary>
    public void Changed(IReadOnlyList<string> changed)
    {
        bool any = false;
        foreach (var d in open.Values.ToArray())
        {
            bool its = changed.Contains(d.Key, StringComparer.OrdinalIgnoreCase);
            if (!its || !File.Exists(Path.Combine(project.Content, d.Key))) continue;
            any = true;
            Try(() => { if (d is ClipsDocument set) set.SetChanged(); else if (!d.Dirty) d.Reload(); });
        }
        if (any || changed.Any(c => c.EndsWith(SkinnedModelFile.Extension, StringComparison.OrdinalIgnoreCase) || c.EndsWith(".btex", StringComparison.OrdinalIgnoreCase))) Undress();
        if (!any) return;
        stale = true;
        clip = Math.Clamp(clip, 0, Math.Max(0, (Clips?.Set.Clips.Count ?? 1) - 1));
    }

    // ---------------------------------------------------------------- the frame
    public void Restart()
    {
        time = 0; placed = RigidMotion.None; heard.Clear();
        if (program != null) { Capture(); AnimatorRun.Start(program, ref parameters, ref layers); foreach (var (name, v) in values) if (program.Parameter(name) is >= 0 and var i) parameters[i] = v; }
    }

    /// <summary>Moves what is shown on, and makes its pose.</summary>
    public void Update(float dt)
    {
        if (stale) { stale = false; if (Machine != null) Rebuild(); }
        step = paused ? 0 : Math.Min(dt, .1f) * pace;
        for (int i = heard.Count - 1; i >= 0; i--) { heard[i] = (heard[i].Text, heard[i].Left - dt); if (heard[i].Left <= 0) heard.RemoveAt(i); }
        if (Clip is { } c && step > 0) Play(c, step);
        else if (program != null && step > 0)
        {
            FiredEvents fired = default;
            int count = run.Advance(program, ref parameters, ref layers, step, kept, ref fired, out var root);
            placed = placed.Then(root);
            for (int i = 0; i < Math.Min(count, 8); i++) Hear($"{fired[i].Name} {fired[i].Text} {fired[i].Value:0.##}  ({program.File.Layers[fired[i].Layer].Name}, {fired[i].Weight:0.00})");
        }
        Pose();
    }

    void Play(AnimationClip c, float by)
    {
        float before = time;
        time += by;
        float length = c.Duration;
        // (one that ends is held a moment and begins again)
        if (!c.Loop && time > length + .6f || length <= 0) { time = 0; placed = RigidMotion.None; return; }
        placed = placed.Then(c.RootBetween(before, time));
        foreach (ref readonly var e in c.Events)
            if (c.Loop ? MathF.Floor((time - e.Time) / length) > MathF.Floor((before - e.Time) / length) : e.Time >= before && e.Time < time) Hear($"{e.Name} {e.Text} {e.Value:0.##}");
    }

    void Hear(string what) { heard.Add((what, 1.2f)); if (heard.Count > 8) heard.RemoveAt(0); }

    /// <summary>The clip at a moment of itself, however far it had come.</summary>
    void Seek(float to)
    {
        if (Clip is not { } c) return;
        time = Math.Clamp(to, 0, c.Duration);
        placed = c.UseRootMotion ? c.RootAt(time) : RigidMotion.None;
        paused = true;
    }
    /// <summary>The moment within the clip.</summary>
    float Moment => Clip is not { } c || c.Duration <= 0 ? 0 : c.Loop && time > c.Duration ? time % c.Duration : Math.Min(time, c.Duration);

    void Pose()
    {
        if (Set is not { } set) return;
        var skeleton = set.Skeleton;
        if (pose?.Count != skeleton.Count) { pose = new Pose(skeleton); difference = new Pose(skeleton.Count); model = new N.Matrix4x4[skeleton.Count]; }
        if (Clip is { } c)
        {
            if (c.Additive) { c.Sample(time, difference, skeleton.Rest); pose.Set(skeleton.Rest); pose.Add(difference, 1); }
            else c.Sample(time, pose, skeleton.Rest);
        }
        else if (program != null) run.Evaluate(program, ref parameters, ref layers, kept, pose);
        else pose.Set(skeleton.Rest);
        pose.ToModel(skeleton.Parents, model);
    }

    N.Matrix4x4 World => placing ? new BoneTransform(placed.Turn, placed.Move).ToMatrix() : N.Matrix4x4.Identity;

    public void Frame()
    {
        if (Set == null || model.Length == 0) return;
        N.Vector3 least = new(float.MaxValue), most = new(float.MinValue);
        foreach (var m in model) { var at = N.Vector3.Transform(m.Translation, World); least = N.Vector3.Min(least, at); most = N.Vector3.Max(most, at); }
        view.Frame(((least + most) / 2, Math.Max(.2f, N.Vector3.Distance(least, most) * .55f)));
    }

    /// <summary>The view's contents, into its viewport.</summary>
    public void Scene()
    {
        Dress();
        view.Grid(4);
        if (Set is { } set)
        {
            var world = World;
            if (mesh && parts != null)
            {
                for (int i = 0; i < skinned.Length; i++) skinned[i] = SkinnedPose.ToFramework(model)[follows[i]];
                gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.Default; gpu.RasterizerState = RasterizerState.CullNone;
                renderer.Draw(parts, skinned, SkinnedPose.ToFramework([world])[0], view.ViewMatrix * view.Projection, new Vector3(view.Eye.X, view.Eye.Y, view.Eye.Z), false, renderer.Material.Techniques["AnimatedPreview"]);
            }
            if (bones || parts == null)
            {
                var skeleton = set.Skeleton;
                Color ink = new(120, 190, 250);
                for (int b = 0; b < model.Length; b++)
                {
                    var at = N.Vector3.Transform(model[b].Translation, world);
                    int up = skeleton.Parents[b];
                    if (up >= 0) view.Line(N.Vector3.Transform(model[up].Translation, world), at, b == bone ? EditorUi.Amber : ink, onTop: true);
                    if (names || b == bone) view.Word(at, skeleton.Names[b], b == bone ? EditorUi.Amber : EditorUi.Dim);
                    if (b != bone) continue;
                    var turned = model[b] * world;
                    float long_ = view.PixelAt(at) * 40;
                    foreach (var (way, color) in new[] { (N.Vector3.UnitX, EditorUi.Red), (N.Vector3.UnitY, new Color(120, 210, 110)), (N.Vector3.UnitZ, new Color(90, 150, 240)) })
                        view.Line(at, at + N.Vector3.Normalize(N.Vector3.TransformNormal(way, turned)) * long_, color, onTop: true);
                }
            }
        }
        if (Clip is { } c) view.Corner($"{c.Name}  {Moment:0.00} / {c.Duration:0.00} s  frame {Moment * c.Rate:0.0} of {c.Frames - 1}");
        Playing();
        foreach (var (text, _) in heard) view.Corner("event: " + text);
        view.DrawLines();
        gpu.BlendState = BlendState.Opaque;
        gpu.DepthStencilState = DepthStencilState.Default;
    }

    // ---------------------------------------------------------------- the mesh
    /// <summary>The mesh the set was last shown with, or the one that lies beside it.</summary>
    void Dress()
    {
        if (SetKey is not { } key || dressed == key) return;
        Undress();
        dressed = key;
        var wanted = project.KeptView<Look>("animation/" + key).Mesh ?? Path.ChangeExtension(key, SkinnedModelFile.Extension);
        if (wanted.Length > 0 && File.Exists(Path.Combine(project.Content, wanted))) Try(() => Wear(wanted));
    }

    void Wear(string key)
    {
        var path = Path.GetFullPath(Path.Combine(project.Content, key));
        string content = Path.Combine(AppContext.BaseDirectory, "Content");
        surfaces ??= new StaticMeshRenderer(gpu, Path.Combine(content, "Surface.cfx"), "", "StaticLit", "StaticFrame");
        renderer ??= new SkinnedMeshRenderer(gpu, Path.Combine(content, "Character.cfx"), "AnimatedCharacter", "AnimatedFrame");
        var data = SkinnedModelFile.Read(path, surfaces, name => Texture(path, name), out var bones);
        var map = Array.ConvertAll(bones, Set.Skeleton.IndexOf);
        int missing = map.Count(b => b < 0);
        if (missing > 0) throw new InvalidDataException($"{key} is not shown: {missing} of its {bones.Length} bones are not in the skeleton ({bones[Array.FindIndex(map, b => b < 0)]})");
        parts = renderer.UploadParts(data, surfaces);
        follows = map; skinned = new Matrix[map.Length];
        meshKey = key;
    }

    StaticMeshRenderer.TextureData Texture(string mesh, string name)
    {
        if (name.Length == 0 || name[0] == '#') return surfaces.ReadTexture(name);
        if (project.TextureFile(mesh, name) is { } file)
            try
            {
                if (file.EndsWith(".btex", StringComparison.OrdinalIgnoreCase)) return StaticMeshRenderer.TextureData.Of(file, PreparedTexture.Read(file));
                var pixels = TexturePreparation.Decode(File.ReadAllBytes(file), out int w, out int h);
                return StaticMeshRenderer.TextureData.Of(file, TexturePreparation.Build(pixels, w, h, new TextureOptions(TextureUse.Colour) { Compress = false }));
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { Console.WriteLine($"editor: {file}: {e.Message}"); }
        return surfaces.ReadTexture("");
    }

    void Undress()
    {
        if (parts != null) foreach (var p in parts) p.Dispose();
        parts = null; meshKey = null; dressed = null;
        // (its textures go too: they may have changed)
        surfaces?.Dispose(); surfaces = null;
    }

    // ---------------------------------------------------------------- keys and files
    /// <summary>A change is one step of undo once the hand lets go.</summary>
    public void Settle() { Commit(); foreach (var d in open.Values) d.Settle(); }

    public void Shortcuts(Func<Keys, bool> pressed, bool ctrl, bool shift)
    {
        if (document == null) return;
        if (ctrl)
        {
            if (pressed(Keys.S)) Save();
            if (pressed(Keys.Z)) Change(shift ? document.Redo : document.Undo);
            if (pressed(Keys.Y)) Change(document.Redo);
            return;
        }
        if (pressed(Keys.Space)) paused = !paused;
        if (pressed(Keys.R)) Restart();
        if (pressed(Keys.F)) Frame();
        if (pressed(Keys.Escape)) linking = null;
        if (pressed(Keys.Delete)) { if (Clips != null) DeleteMark(); else DeleteChosen(); }
        if (Clip is not { } c) return;
        if (pressed(Keys.Left)) Seek((MathF.Ceiling(Moment * c.Rate - .01f) - 1) / c.Rate);
        if (pressed(Keys.Right)) Seek((MathF.Floor(Moment * c.Rate + .01f) + 1) / c.Rate);
        if (pressed(Keys.Home)) Seek(0);
        if (pressed(Keys.End)) Seek(c.Duration);
        if (pressed(Keys.Up)) Select(clip - 1);
        if (pressed(Keys.Down)) Select(clip + 1);
        if (pressed(Keys.E)) AddMark();
    }

    void Select(int to)
    {
        if (to < 0 || to >= Clips.Set.Clips.Count) return;
        Commit();
        clip = to; mark = -1;
        Restart();
    }

    /// <summary>Changes the document as a whole (a step back, its file again).</summary>
    void Change(Action what)
    {
        Commit();
        if (!Try(what)) return;
        stale = true;
        mark = Math.Min(mark, (Clip?.Events.Length ?? 0) - 1);
    }

    void Save() => Try(() =>
    {
        Commit();
        bool fresh = !File.Exists(document.Path);
        document.Save();
        Drop(document.Key);
        if (fresh) project.ForgetAssets();
        say($"saved {document.Path}", false);
    });

    string Left(string key) => Path.Combine(project.UnsavedAnimations, key + Waiting);
    void Drop(string key) { if (File.Exists(Left(key))) File.Delete(Left(key)); }

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    public void KeepUnsaved()
    {
        Commit();
        foreach (var d in open.Values)
            Try(() => { if (d.Pending() is { } text) Runtime.Entities.PrefabFile.SaveText(Left(d.Key), text); else Drop(d.Key); });
    }

    /// <summary>The key typed for a machine that is to be made, or null with the reason said.</summary>
    string TypedKey(string guess, string button)
    {
        if (freshKey.Trim().Length == 0)
        {
            freshKey = guess;
            say(guess.Length > 0 ? $"its new name is in the box under the search: change it, then {button} again" : "type its name first, with folders: People/walker", false);
            return null;
        }
        if (PrefabFiles.KeyOf(freshKey) is not { } key) { say("type its name first, with folders: People/walker", true); return null; }
        if (!key.EndsWith(AnimatorFile.Extension, StringComparison.OrdinalIgnoreCase)) key += AnimatorFile.Extension;
        if (Files().Concat(open.Keys).Any(k => k.Equals(key, StringComparison.OrdinalIgnoreCase))) { say($"{key} is there already", true); return null; }
        freshKey = "";
        return key;
    }

    void New()
    {
        var its = Clips?.Key ?? project.Assets(AnimationSet.Extension).FirstOrDefault();
        if (TypedKey(its == null ? "" : its[..^AnimationSet.Extension.Length], "NEW MACHINE") is not { } key) return;
        Try(() =>
        {
            var file = new AnimatorFile { Set = its?[..^AnimationSet.Extension.Length] ?? "" };
            var layer = new AnimatorLayer { Name = "Base" };
            string first = its == null ? "" : SetOf(file.Set).Clips.Find(c => !c.Additive)?.Name ?? "";
            layer.States.Add(new() { Name = first.Length > 0 ? first : "Start", Motion = new() { Clip = first } });
            file.Layers.Add(layer);
            open[key] = new MachineDocument(project.Content, key, fresh: file);
            Show(open[key]);
            say($"{key}: new, written with SAVE", false);
        });
    }

    /// <summary>
    /// Clips nobody has drawn yet for the skeleton of the set shown, in a set of their own, written at once, and a machine over them.
    /// </summary>
    void Placeholders()
    {
        if (Clips == null || TypedKey(Clips.Key[..^AnimationSet.Extension.Length] + "_placeholder", "PLACEHOLDERS") is not { } key) return;
        Try(() =>
        {
            string its = key[..^AnimatorFile.Extension.Length], path = Path.Combine(project.Content, its + AnimationSet.Extension);
            if (File.Exists(path)) { say($"{its}{AnimationSet.Extension} is there already", true); return; }
            var rig = new FigureRig(Clips.Set.Skeleton);
            var made = PlaceholderClips.Make(rig, PlaceholderClips.All);
            made.Save(path);
            project.ForgetAssets();
            Forget();
            open[key] = new MachineDocument(project.Content, key, fresh: PlaceholderClips.Machine(made, its, rig.Scale));
            Show(open[key]);
            say($"{its}{AnimationSet.Extension}: {made.Clips.Count} clips to replace one by one; the machine over them is written with SAVE", false);
        });
    }

    void Copy()
    {
        if (TypedKey(document.Key[..^AnimatorFile.Extension.Length] + "_copy", "COPY") is not { } key) return;
        Try(() =>
        {
            open[key] = new MachineDocument(project.Content, key, document.Now());
            Show(open[key]);
            say($"{key}: a copy, written with SAVE", false);
        });
    }

    void Delete()
    {
        var key = document.Key;
        if (asked != key) { asked = key; say($"DELETE again to delete {key}{(document.Dirty ? ", unsaved changes too" : "")}. Prefabs and the game's code may name it: the editor does not look there", true); return; }
        Try(() =>
        {
            var kept = Path.Combine(project.Deleted, "Animations", key);
            if (File.Exists(document.Path)) { Directory.CreateDirectory(Path.GetDirectoryName(kept)); File.Move(document.Path, kept, true); }
            open.Remove(key);
            Drop(key);
            document = null; asked = null;
            Forget();
            project.ForgetAssets();
            if (Files().FirstOrDefault() is { } next) Open(next);
            say($"deleted {key}; its file is in {project.Deleted}", false);
        });
    }

    // ---------------------------------------------------------------- names being typed
    // A name is given once it is typed whole: every letter on the way could be another thing's name.
    (string Id, string Text, Action<string> Give)? draft;

    void Commit()
    {
        if (draft is not { } d) return;
        draft = null;
        d.Give(d.Text.Trim());
    }

    /// <summary>A name's box. <paramref name="taken"/>: other things have it; <paramref name="give"/>: makes it the thing's name and all that say it follow.</summary>
    void Name(string id, string now, Func<string, bool> taken, Action<string> give)
    {
        var text = draft is { } d && d.Id == id ? d.Text : now;
        if (ui.Text(id, ref text, "its name", clears: false))
            draft = (id, text, to =>
            {
                if (to == now) return;
                if (to.Length == 0 || taken(to)) { say(to.Length == 0 ? "it needs a name" : $"{to} is there already", true); return; }
                give(to);
            });
        else if (!ui.Typing && draft?.Id == id) Commit();
    }

    // ---------------------------------------------------------------- the panels
    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("top animation", at, EditorUi.Edge);
        ui.Columns(16);
        bool any = document != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {document.Path} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", help: "Reads the file again (undo brings the changes back)", enabled: any)) Change(document.Reload);
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Change(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Change(document.Redo);
        if (ui.Button(paused ? "PLAY" : "PAUSE", paused, "Space")) paused = !paused;
        if (ui.Button("RESTART", help: "From the start, back where it stood (R)", enabled: any)) Restart();
        if (ui.Button("x 1", pace == 1, "At its own pace")) pace = 1;
        if (ui.Button("x 1/4", pace == .25f, "Four times slower")) pace = .25f;
        if (ui.Button("x 1/16", pace == .0625f, "Sixteen times slower")) pace = .0625f;
        if (ui.Button("MOVE", placing, "The body goes where its root motion takes it; off: it stays in place")) { placing = !placing; placed = RigidMotion.None; }
        if (ui.Button("BONES", bones, "The skeleton over the mesh")) bones = !bones;
        if (ui.Button("NAMES", names, "The bones' names")) names = !names;
        if (ui.Button("MESH", mesh, meshKey ?? "no mesh: choose one on the right")) mesh = !mesh;
        if (ui.Button("FRAME", help: "The whole body in view (F)", enabled: any)) Frame();
        ui.EndPanel();
    }

    /// <summary>How much of the middle the timeline or the machine's states take, from its bottom.</summary>
    public int Low(Rectangle area) => Machine != null ? area.Height * 9 / 20 : ui.Row * 6 + 12;

    public void Draw(Rectangle left, Rectangle low, Rectangle right)
    {
        int head = ui.Row * 5 + 10, list = left.Height * 2 / 5;
        ui.BeginPanel("animation search", new Rectangle(left.X, left.Y, left.Width, head));
        ui.Label("ANIMATION SETS AND MACHINES", EditorUi.Ink);
        ui.Text("animation search", ref search, "search, * unsaved");
        ui.Text("animation new", ref freshKey, "Folder/name, for the buttons below");
        ui.Columns(3);
        if (ui.Button("NEW MACHINE", help: "Makes a state machine by the name above over the set shown")) New();
        if (ui.Button("COPY", help: "A copy of the machine by the name above", enabled: Machine != null)) Copy();
        if (ui.Button("DELETE", asked != null, "Deletes the machine's file", enabled: Machine != null)) Delete();
        ui.Columns(1);
        if (ui.Button("PLACEHOLDERS", help: "Makes stand-in clips for the skeleton of the set shown, and a machine over them, by the name above", enabled: Clips != null)) Placeholders();
        ui.EndPanel();
        ui.BeginPanel("animation files", new Rectangle(left.X, left.Y + head, left.Width, list - head));
        var chosen = EntityEditor.List(ui, Files().Concat(open.Keys), search.Trim(), document?.Key, k => open.TryGetValue(k, out var d) && d.Dirty);
        if (document == null) ui.Paragraph($"none yet: a model with clips makes a {AnimationSet.Extension} when it is imported (Docs/AssetImport.md)");
        ui.EndPanel();
        var under = new Rectangle(left.X, left.Y + list, left.Width, left.Height - list);
        if (Machine != null) { Parts(under); Graph(low); }
        else { ClipList(under); Timeline(low); }
        ui.BeginPanel("animation fields", right);
        if (Machine != null) MachineFields(); else if (Clips != null) ClipFields();
        ui.EndPanel();
        if (chosen != null && chosen != document?.Key) Open(chosen);
    }

    // ---------------------------------------------------------------- a set
    void ClipList(Rectangle at)
    {
        ui.BeginPanel("clips", at);
        ui.Label(Clips == null ? "CLIPS" : $"CLIPS OF {Clips.Key}", EditorUi.Ink);
        int to = -1;
        for (int i = 0; i < (Clips?.Set.Clips.Count ?? 0); i++)
        {
            if (ui.SkipRow()) continue;
            var c = Clips.Set.Clips[i];
            string end = $"{(c.Loop ? "loop " : "")}{(c.Additive ? "add " : "")}{(c.HasRootMotion ? "root " : "")}{c.Duration:0.00} s";
            if (ui.Entry(c.Name, i == clip, Clips.Noted(c) ? EditorUi.Amber : EditorUi.Ink, end, help: Clips.Noted(c) ? "Something of it is said here in place of what its file says" : null)) to = i;
        }
        ui.EndPanel();
        if (to >= 0) Select(to);
    }

    void Timeline(Rectangle at)
    {
        ui.BeginPanel("timeline", at, EditorUi.Edge);
        if (Clip is not { } c) { ui.EndPanel(); return; }
        ui.Columns(8);
        if (ui.Button("|<", help: "Home")) Seek(0);
        if (ui.Button("<", help: "A frame back (left)")) Seek((MathF.Ceiling(Moment * c.Rate - .01f) - 1) / c.Rate);
        if (ui.Button(paused ? "PLAY" : "PAUSE", help: "Space")) paused = !paused;
        if (ui.Button(">", help: "A frame on (right)")) Seek((MathF.Floor(Moment * c.Rate + .01f) + 1) / c.Rate);
        if (ui.Button(">|", help: "End")) Seek(c.Duration);
        if (ui.Button("ADD EVENT", help: "At the moment shown (E)")) AddMark();
        if (ui.Button("DELETE EVENT", help: "Del", enabled: mark >= 0)) DeleteMark();
        ui.Label(mark >= 0 ? $"event {mark + 1} of {c.Events.Length}" : $"{c.Events.Length} events");
        var field = ui.Field(ui.Row * 4);
        float length = Math.Max(c.Duration, 1e-4f);
        float X(float t) => field.X + 8 + (field.Width - 16) * (t / length);
        float Of(int x) => Math.Clamp((x - field.X - 8f) / (field.Width - 16), 0, 1) * length;
        // A tick a frame where there is room, a number each few.
        float gap = (field.Width - 16f) / Math.Max(1, c.Frames - 1);
        int ticks = Math.Max(1, (int)MathF.Ceiling(5 / gap)), words = Nice((int)MathF.Ceiling(ui.Letter * 5 / gap));
        for (int f = 0; f < c.Frames; f += ticks) ui.Box(new((int)X(f / c.Rate), field.Y, 1, ui.Row / 3), EditorUi.Over);
        for (int f = 0; f < c.Frames; f += words)
        {
            ui.Box(new((int)X(f / c.Rate), field.Y, 1, ui.Row), EditorUi.Dim);
            ui.Words(f.ToString(), (int)X(f / c.Rate) + 3, field.Y + 2, EditorUi.Dim, ui.Letter * 5);
        }
        // The events, taken before the line under them.
        float? moved = null;
        for (int i = 0; i < c.Events.Length; i++)
        {
            var e = c.Events[i];
            int x = (int)X(e.Time), high = field.Y + ui.Row * (2 + i % 2);
            var flag = new Rectangle(x, high, Math.Max(ui.Letter * (e.Name?.Length ?? 0) + 8, 12), ui.Row - 2);
            bool on = i == mark;
            var (pressed, held) = ui.Drag("event" + i, ui.Hovers(flag, $"{e.Name} {e.Text}: drag it along the clip"));
            if (pressed) mark = i;
            else if (held && on && ui.PointerMoved.X != 0) moved = Of(ui.Pointer.X);
            ui.Box(new(x, field.Y + ui.Row, 1, field.Bottom - field.Y - ui.Row), on ? EditorUi.Amber : EditorUi.Dim);
            ui.Box(flag, on ? EditorUi.On : EditorUi.Over);
            ui.Words(e.Name ?? "", x + 4, high + 1, EditorUi.Ink, flag.Width);
        }
        if (moved is { } to) { var e = c.Events[mark]; e.Time = to; Put(e); }
        if (ui.Drag("time", ui.Hovers(field)).Held) Seek(Of(ui.Pointer.X));
        ui.Box(new((int)X(Moment) - 1, field.Y, 2, field.Height), EditorUi.Amber);
        ui.EndPanel();

        static int Nice(int least) { for (int n = 1; ; n *= 10) foreach (int k in new[] { n, n * 2, n * 5 }) if (k >= least) return k; }
    }

    void AddMark()
    {
        if (Clip is not { } c) return;
        var e = new AnimationEvent { Name = "event", Time = Moment };
        c.SetEvents([.. c.Events, e]);
        mark = Array.IndexOf(c.Events.ToArray(), e);
        Touched();
    }

    void DeleteMark()
    {
        if (Clip is not { } c || mark < 0 || mark >= c.Events.Length) return;
        var list = c.Events.ToArray().ToList();
        list.RemoveAt(mark);
        c.SetEvents(list);
        mark = -1;
        Touched();
    }

    /// <summary>The selected event's values anew; it stays the selected one wherever its time puts it.</summary>
    void Put(AnimationEvent e)
    {
        var c = Clip;
        var list = c.Events.ToArray();
        list[mark] = e;
        // (the order SetEvents gives: by time, equal ones as they stood)
        int at = 0;
        for (int i = 0; i < list.Length; i++) if (i != mark && (list[i].Time < e.Time || list[i].Time == e.Time && i < mark)) at++;
        c.SetEvents(list);
        // (its handle goes with it while it is dragged past another)
        if (at != mark) ui.Hand("event" + mark, "event" + at);
        mark = at;
        Touched();
    }

    void Touched() { document.Touch(); stale = true; }

    void ClipFields()
    {
        if (Clip is not { } c) { ui.Paragraph("The set has no clips: a skeleton alone, for other sets' clips to be made for."); MeshChoice(); return; }
        ui.Paragraph(c.Name, EditorUi.Ink);
        ui.Label($"{c.Frames} frames at {c.Rate:0.##} a second, {c.Bytes / 1024f:0.0} KB");
        if (c.Additive) ui.Paragraph("Additive: the difference from a pose, shown here over the rest pose.");
        if (ui.Toggle("Loop", c.Loop, "Begins again at its end; its last frame is its first")) { c.Loop = !c.Loop; Restart(); Touched(); }
        if (c.HasRootMotion)
        {
            if (ui.Toggle("Use its root motion", c.UseRootMotion, "The body goes along with the clip; off: it plays in place")) { c.UseRootMotion = !c.UseRootMotion; Restart(); Touched(); }
            var all = c.RootAt(c.Duration);
            ui.Label($"moves {all.Move.X:0.00}, {all.Move.Y:0.00}, {all.Move.Z:0.00} m, turns {2 * MathF.Atan2(all.Turn.Y, all.Turn.W) * 180 / MathF.PI:0} deg");
        }
        else ui.Paragraph("No root motion in it: the import's RootMotion and RootBone take it out of the bones (Docs/AssetImport.md).");
        if (ui.Button("AS ITS FILE HAS IT", help: "Forgets what is said here about this clip", enabled: Clips.Noted(c))) { Clips.Revert(c); mark = -1; stale = true; }

        if (ui.Section("EVENTS"))
        {
            for (int i = 0; i < c.Events.Length; i++)
                if (ui.Entry(c.Events[i].Name ?? "", i == mark, EditorUi.Ink, $"{c.Events[i].Time:0.000} s")) { mark = i; Seek(c.Events[i].Time); }
            if (mark >= 0 && mark < c.Events.Length)
            {
                ui.Space();
                var e = c.Events[mark];
                string name = e.Name ?? "", text = e.Text ?? "";
                bool changed = ui.Text($"event name {mark}", ref name, "its name", clears: false);
                changed |= ui.Number("event time", "Time", ref e.Time, c.Duration / 400 + 1e-4f, 0, c.Duration, help: "Seconds from the clip's start");
                changed |= ui.Number("event value", "Value", ref e.Value, .01f, -1e6f, 1e6f, help: "What the game makes of it: how loud, how strong");
                changed |= ui.Text($"event text {mark}", ref text, "text for the game: a sound, a bone", clears: false);
                if (changed) { e.Name = name; e.Text = text; Put(e); }
            }
        }
        MeshChoice();
        if (!ui.Section("SKELETON", closed: true)) return;
        var skeleton = Set.Skeleton;
        for (int b = 0; b < skeleton.Count; b++)
        {
            if (ui.SkipRow()) continue;
            int depth = 0;
            for (int up = skeleton.Parents[b]; up >= 0; up = skeleton.Parents[up]) depth++;
            if (ui.Entry(new string(' ', Math.Min(depth, 24)) + skeleton.Names[b], b == bone, EditorUi.Ink, c.Moves(b) ? "moves" : "")) bone = b == bone ? -1 : b;
        }
    }

    void MeshChoice()
    {
        if (SetKey is not { } key || !ui.Section("MESH TO SHOW IT ON", closed: parts != null)) return;
        var now = meshKey ?? "";
        if (!Pick("mesh", "Mesh", ref now, project.Assets(SkinnedModelFile.Extension), "none")) return;
        project.KeepView("animation/" + key, new Look { Mesh = now });
        Undress();
    }

    /// <summary>One of a list by its name, behind a line that opens it. <paramref name="none"/>: the word for an empty choice, null where one must be made.</summary>
    bool Pick(string id, string label, ref string value, IEnumerable<string> of, string none = null)
    {
        if (!ui.Fold(id, $"{label}: {(value.Length > 0 ? value : none ?? "-")}")) return false;
        string wanted = searches.GetValueOrDefault(id, "");
        if (ui.Text(id + ".search", ref wanted, "search")) searches[id] = wanted;
        bool changed = false;
        if (none != null && ui.Item("  " + none, value.Length == 0)) { changed = value.Length > 0; value = ""; }
        int shown = 0;
        foreach (var one in of)
        {
            if (!one.Contains(wanted.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (++shown > 60) { ui.Label("more: search for them"); break; }
            if (ui.Item("  " + one, one == value)) { changed |= value != one; value = one; }
        }
        return changed;
    }
    readonly Dictionary<string, string> searches = new();

    bool Choose<T>(string id, string label, ref T value, string help = null) where T : struct, Enum
    {
        if (!ui.Fold(id, $"{label}: {value}")) return false;
        bool changed = false;
        foreach (var one in Enum.GetValues<T>()) if (ui.Item("  " + one, one.Equals(value), help: help)) { changed |= !one.Equals(value); value = one; }
        return changed;
    }

    public void Dispose() { Undress(); renderer?.Dispose(); }
}
