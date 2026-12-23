using System.Reflection;
using CodexEngine.Rendering;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.ShaderGraphs;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The project's materials, in place of the prefabs: the files and what the open one is shown on at the left, it in the stock
/// frame's light in the middle, all its fields at the right. Every change shows at once; the file is written with SAVE.
/// </summary>
public sealed class MaterialView : IDisposable
{
    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly MeshCache meshes;
    readonly AssetPictures pictures;
    readonly MaterialPicture picture;
    readonly Action<string, bool> say;
    readonly Action<string> openPrefab, saved, openGraph;
    readonly Func<string, string> sourceOf;
    readonly Dictionary<string, MaterialDocument> open = new(StringComparer.OrdinalIgnoreCase);
    MaterialDocument document;
    string search = "", freshName = "", mesh = "#sphere", meshSearch = "", parentSearch = "", asked, shown;
    readonly Dictionary<string, string> searches = new();
    /// <summary>The files that name the open material, once looked for.</summary>
    List<string> users;
    bool changed, turning, ground = true;

    static readonly Dictionary<string, PropertyInfo> fields = typeof(MaterialFile).GetProperties(BindingFlags.Public | BindingFlags.Instance).ToDictionary(p => p.Name);

    public string Title => document == null ? "no material" : document.Name + (document.Dirty ? " *" : "");
    public bool Any => document != null;
    /// <summary>Textures are still being read.</summary>
    public bool Loading => picture.Materials.Waiting > 0;

    /// <param name="sourceOf">The source a file was imported from, or null.</param>
    /// <param name="saved">Told of a file written or taken away, from the content folder.</param>
    public MaterialView(GraphicsDevice gpu, EditorProject project, EditorUi ui, EditorView view, MeshCache meshes, AssetPictures pictures, Action<string, bool> say, Action<string> openPrefab, Action<string> saved, Func<string, string> sourceOf, Action<string> openGraph, string first)
    {
        this.project = project; this.ui = ui; this.view = view; this.meshes = meshes; this.pictures = pictures; this.say = say; this.openPrefab = openPrefab; this.saved = saved; this.sourceOf = sourceOf; this.openGraph = openGraph;
        picture = new MaterialPicture(gpu, view, meshes, project.Content);
        if (!picture.Materials.Supported) say("this graphics device cannot draw by materials: they can be edited, not seen", true);
        int taken = 0;
        if (Directory.Exists(project.UnsavedMaterials))
            foreach (string file in Directory.GetFiles(project.UnsavedMaterials, "*" + MaterialFile.Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                string name = Path.GetRelativePath(project.UnsavedMaterials, file).Replace('\\', '/');
                Try(() => { document = open[name] = new MaterialDocument(project.Content, name, TextOf, File.ReadAllText(file)); picture.Materials.Set(name, document.Text); taken++; });
            }
        if (taken > 0) say($"took up {taken} materials left unsaved last time (marked): SAVE keeps the changes, RELOAD drops them", true);
        if (first != null && !first.EndsWith(MaterialFile.Extension, StringComparison.OrdinalIgnoreCase)) first += MaterialFile.Extension;
        if (first != null && !File.Exists(Path.Combine(project.Content, first)) && !open.ContainsKey(first)) { say($"no material {first}", true); first = null; }
        first ??= document?.Name ?? Names.FirstOrDefault();
        if (first != null) Open(first);
        Frame();
    }

    string[] Names => project.Assets(MaterialFile.Extension);

    /// <summary>A material's text as it stands here, or its file's.</summary>
    string TextOf(string name) => open.TryGetValue(name.Replace('\\', '/'), out var d) ? d.Text : File.ReadAllText(Path.Combine(project.Content, name));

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
            // (a parent may have changed since it was last looked at)
            if (open.TryGetValue(name, out var d)) d.Refresh();
            else open[name] = d = new MaterialDocument(project.Content, name, TextOf);
            document = d;
            asked = null; users = null; shown = null;
        });
    }

    public void Frame()
    {
        if (mesh[0] == '#') { view.Frame((new N.Vector3(0, mesh == "#plane" ? 0 : .5f, 0), mesh == "#plane" ? 1.2f : .75f)); return; }
        if (meshes.Get(Symbol.Of(mesh)) is { } its) view.Frame((its.Center, Math.Max(.01f, its.Radius)));
    }

    /// <summary>Files of the content folder changed: what is shown is made of them anew. A material open here and not changed is read again.</summary>
    public void Reimported(IReadOnlyList<string> files)
    {
        picture.Forget(files);
        foreach (string file in files) if (open.TryGetValue(file, out var its) && !its.Dirty && File.Exists(its.Path)) Try(() => { its.Reload(); picture.Materials.Set(its.Name, its.Text); });
        foreach (var d in open.Values) if (d.File.Parent.Length > 0) Try(d.Refresh);
        shown = null; graphShader = null;
    }

    // ---------------------------------------------------------------- the frame
    /// <summary>The picture into the view's area; the view has begun.</summary>
    public void Scene(float dt)
    {
        if (document != null)
        {
            string now = document.Text;
            if (now != shown)
            {
                // (as it is, right or wrong, only once)
                shown = now;
                Try(() => picture.Materials.Set(document.Name, now));
            }
        }
        if (ground) view.Grid(2);
        picture.Draw(mesh, document?.Name ?? "", dt);
    }

    /// <summary>The left button held in the view turns the sun.</summary>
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

    public void Shortcuts(Func<Keys, bool> pressed, bool ctrl, bool shift)
    {
        if (ctrl && document != null)
        {
            if (pressed(Keys.S)) Save();
            if (pressed(Keys.Z)) Try(shift ? document.Redo : document.Undo);
            if (pressed(Keys.Y)) Try(document.Redo);
        }
        if (ctrl) return;
        if (pressed(Keys.F)) Frame();
        if (pressed(Keys.K)) picture.Lamp = !picture.Lamp;
    }

    // ---------------------------------------------------------------- files
    void Save() => Try(() =>
    {
        bool fresh = !File.Exists(document.Path);
        document.Save();
        Drop(document.Name);
        if (fresh) project.ForgetAssets();
        saved(document.Name);
        say($"saved {document.Path}", false);
    });

    string UnsavedOf(string name) => Path.Combine(project.UnsavedMaterials, name);
    void Drop(string name) { if (File.Exists(UnsavedOf(name))) File.Delete(UnsavedOf(name)); }

    /// <summary>Writes what is not saved where the next start takes it up.</summary>
    public void KeepUnsaved()
    {
        foreach (var d in open.Values)
            Try(() => { if (d.Pending() is { } text) PrefabFile.SaveText(UnsavedOf(d.Name), text); else Drop(d.Name); });
    }

    static string Short(string name) => name.EndsWith(MaterialFile.Extension, StringComparison.OrdinalIgnoreCase) ? name[..^MaterialFile.Extension.Length] : name;

    /// <summary>The file typed for a material that is to be made, or null with the reason said.</summary>
    string TypedName(string guess, string button)
    {
        const string Ask = "type its name first, with folders from the content folder: Materials/brick";
        if (freshName.Trim().Length == 0)
        {
            freshName = guess;
            say(guess.Length > 0 ? $"its new name is in the box under the search: change it, then {button} again" : Ask, false);
            return null;
        }
        if (PrefabFiles.KeyOf(Short(freshName.Trim())) is not { } key) { say(Ask, true); return null; }
        string name = key + MaterialFile.Extension;
        if (open.ContainsKey(name) || File.Exists(Path.Combine(project.Content, name))) { say($"{name} is there already", true); return null; }
        freshName = "";
        return name;
    }

    /// <summary>A material with no file yet, holding this.</summary>
    void Begin(string name, string text, string what) => Try(() =>
    {
        open[name] = new MaterialDocument(project.Content, name, TextOf, text);
        Open(name);
        say($"{name}: {what}, written with SAVE", false);
    });

    static string Named(string name) => Path.GetFileName(Short(name));

    void Copy()
    {
        if (TypedName(Short(document.Name) + "_copy", "COPY") is not { } name) return;
        document.Settle();
        var fields = System.Text.Json.Nodes.JsonNode.Parse(document.Text).AsObject();
        fields[nameof(MaterialFile.Name)] = Named(name);
        Begin(name, ComponentJson.Text(fields), "a copy");
    }

    void Child()
    {
        if (TypedName(Short(document.Name) + "_child", "CHILD") is not { } name) return;
        document.Settle();
        Begin(name, new System.Text.Json.Nodes.JsonObject { ["Version"] = MaterialFile.CurrentVersion, ["Name"] = Named(name), ["Parent"] = document.Name }.ToJsonString(), $"made from {document.Name}");
    }

    void Delete()
    {
        string name = document.Name;
        if (asked != name)
        {
            users = MaterialUsers.Of(project, name);
            foreach (var d in open.Values) if (d != document && d.File.Parent.Equals(name, StringComparison.OrdinalIgnoreCase)) { say($"not deleted: {d.Name} is made from it", true); return; }
            if (users.Count > 0) { say($"not deleted: {users.Count} files name it, listed at the right under USED BY", true); return; }
            asked = name;
            say($"DELETE again to delete {name}{(document.Dirty ? ", unsaved changes too" : "")}. The game's code may name it: the editor does not look there", true);
            return;
        }
        Try(() =>
        {
            asked = null;
            if (File.Exists(document.Path))
            {
                string kept = Path.Combine(project.Deleted, "Materials", name);
                Directory.CreateDirectory(Path.GetDirectoryName(kept));
                File.Move(document.Path, kept, true);
            }
            open.Remove(name);
            Drop(name);
            document = null; users = null;
            project.ForgetAssets();
            Try(() => picture.Materials.Set(name, null));
            saved(name);
            if (Names.Length > 0) Open(Names[0]);
            say($"deleted {name}; its file is in {project.Deleted}", false);
        });
    }

    // ---------------------------------------------------------------- the panels
    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("top materials", at, EditorUi.Edge);
        ui.Columns(11);
        bool any = document != null;
        if (ui.Button(document?.Dirty == true ? "SAVE *" : "SAVE", document?.Dirty == true, any ? $"Writes {document.Path} (Ctrl+S)" : null, enabled: any)) Save();
        if (ui.Button("RELOAD", help: "Reads the file again (undo brings the changes back)", enabled: any)) Try(document.Reload);
        if (ui.Button("UNDO", help: "Ctrl+Z", enabled: document?.CanUndo == true)) Try(document.Undo);
        if (ui.Button("REDO", help: "Ctrl+Y", enabled: document?.CanRedo == true)) Try(document.Redo);
        foreach (string shape in PreviewShapes.Names)
            if (ui.Button(shape.ToUpperInvariant(), mesh == "#" + shape, "Shows it on this")) { mesh = "#" + shape; Frame(); }
        if (ui.Button("LAMP", picture.Lamp, "A white lamp near the camera, for its highlight and shadow (K)")) picture.Lamp = !picture.Lamp;
        if (ui.Button("GROUND", ground, "The grid it stands on")) ground = !ground;
        if (ui.Button("FRAME", help: "All of it in view (F)")) Frame();
        if (Loading) ui.Label("reading textures");
        ui.EndPanel();
    }

    public void Draw(Rectangle left, Rectangle right)
    {
        int list = left.Height * 3 / 5;
        List(new Rectangle(left.X, left.Y, left.Width, list));
        Shown(new Rectangle(left.X, left.Y + list, left.Width, left.Height - list));
        ui.BeginPanel("material fields", right);
        if (document == null) ui.Paragraph("No material is open: NEW makes one by the name typed at the left.");
        else
        {
            changed = false;
            var its = document;
            Try(() => Fields(document.File));
            if (changed && document == its) document.Touch();
        }
        ui.EndPanel();
    }

    void List(Rectangle at)
    {
        int head = ui.Row * 4 + 10;
        ui.BeginPanel("material search", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label("MATERIALS", EditorUi.Ink);
        ui.Text("material search", ref search, "search, * unsaved");
        ui.Text("material new", ref freshName, "Folder/name, for the buttons below");
        ui.Columns(4);
        bool any = document != null;
        if (ui.Button("NEW", help: "Makes a material by the name above") && TypedName("", "NEW") is { } name) Begin(name, null, "new");
        if (ui.Button("COPY", help: "Makes a copy of the open material by the name above", enabled: any)) Copy();
        if (ui.Button("CHILD", help: "Makes a material from the open one, which holds only what is changed in it", enabled: any)) Child();
        if (ui.Button("DELETE", any && asked == document.Name, "Deletes the open material, when no file names it", enabled: any)) Delete();
        ui.EndPanel();
        ui.BeginPanel("materials", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        bool Dirty(string key) => open.TryGetValue(key + MaterialFile.Extension, out var d) && d.Dirty;
        var chosen = EntityEditor.List(ui, Names.Concat(open.Keys).Select(Short), search.Trim(), document == null ? null : Short(document.Name), Dirty);
        if (Names.Length + open.Count == 0) ui.Label("none yet in " + project.Content);
        ui.EndPanel();
        if (chosen != null && chosen + MaterialFile.Extension != document?.Name) Open(chosen + MaterialFile.Extension);
    }

    void Shown(Rectangle at)
    {
        ui.BeginPanel("material shown", at);
        ui.Label("THE LIGHT", EditorUi.Ink);
        ui.Columns(2);
        float turn = picture.Turn * 180 / MathF.PI, height = picture.Height * 180 / MathF.PI;
        if (ui.Number("sun turn", "round", ref turn, .5f, -180, 180, "0", help: "Degrees. Or drag with the left button in the view")) picture.Turn = turn * MathF.PI / 180;
        if (ui.Number("sun height", "height", ref height, .5f, -11, 90, "0", help: "Degrees over the horizon")) picture.Height = height * MathF.PI / 180;
        ui.Label(mesh[0] == '#' ? "SHOWN ON A " + mesh[1..].ToUpperInvariant() : "SHOWN ON " + mesh, EditorUi.Ink);
        ui.Text("material mesh", ref meshSearch, "search a mesh to show it on");
        int count = 0;
        foreach (string path in project.Assets(".brm"))
        {
            if (!path.Contains(meshSearch.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (++count > 60) { ui.Label("more: search for them"); break; }
            if (ui.Item(path, path == mesh, help: "All of it in this material; a mesh that has it already is shown as it is")) { mesh = path; Frame(); }
        }
        ui.EndPanel();
    }

    // ---------------------------------------------------------------- the fields
    Color? Ink(string field) => document.Changed.Contains(field) ? EditorUi.Amber : null;

    /// <summary>A right click on what comes next puts the field back.</summary>
    void Back(string field, int rows = 1)
    {
        if (!ui.RightClickNext(rows) || !document.Changed.Contains(field)) return;
        document.Reset(field);
        changed = false;
        throw stop;
    }
    // (the fields being gone through are those of before)
    static readonly OperationCanceledException stop = new();

    void Fields(MaterialFile f)
    {
        try { AllFields(f); }
        catch (OperationCanceledException e) when (e == stop) { }
    }

    void AllFields(MaterialFile f)
    {
        string name = f.Name;
        if (ui.Text(document.Name + " name", ref name, "its name", clears: false)) { f.Name = name; changed = true; }
        ui.Label(f.Parent.Length > 0 ? "amber: changed here; right click: as the parent has it" : "amber: set here; right click: as in a new one");
        if (sourceOf(document.Name) is { } source) ui.Paragraph($"Imported from {source}: a new import writes the file anew. To keep changes make a CHILD of it and give that to the mesh.", EditorUi.Amber);
        ParentOf(f);

        if (ui.Section("SHADING"))
        {
            Choice(nameof(MaterialFile.Shading), f.Shading, 3);
            Choice(nameof(MaterialFile.Alpha), f.Alpha, 3);
            if (f.Alpha == MaterialAlpha.Mask) Number(nameof(MaterialFile.AlphaCutoff), "cut out below alpha", 0, 1, .005f);
            Toggle(nameof(MaterialFile.DoubleSided), "double sided", "Drawn from behind as well");
            Toggle(nameof(MaterialFile.ReceivesDecals), "receives decals", "Decals of the scene lie on it");
            Toggle(nameof(MaterialFile.CastsShadows), "casts shadows", "One that is seen through casts none");
            if (f.Shading is MaterialShading.Skin or MaterialShading.Foliage) Number(nameof(MaterialFile.Scatter), "light goes through", 0, 1, .005f);
        }
        if (ui.Section("COLOUR"))
        {
            Colours(nameof(MaterialFile.BaseColor), "base colour (linear)", 1);
            Map(nameof(MaterialFile.BaseColorMap), "base colour map");
            Colours(nameof(MaterialFile.Tint), "tint (over the colour as shown)", 4);
            Toggle(nameof(MaterialFile.MeshColors), "the mesh's colours too", "The colours in the mesh's vertices multiply the base colour");
        }
        if (ui.Section("SURFACE"))
        {
            Number(nameof(MaterialFile.Metallic), "metallic", 0, 1, .005f);
            Number(nameof(MaterialFile.Roughness), "roughness", 0, 1, .005f);
            Map(nameof(MaterialFile.MetallicRoughnessMap), "roughness (g), metal (b) map");
            Map(nameof(MaterialFile.NormalMap), "normal map");
            if (f.NormalMap != null) Number(nameof(MaterialFile.NormalScale), "its strength", 0, 4, .01f);
            Map(nameof(MaterialFile.OcclusionMap), "occlusion map (r)");
            if (f.OcclusionMap != null) Number(nameof(MaterialFile.OcclusionStrength), "its strength", 0, 1, .005f);
        }
        if (ui.Section("GLOW"))
        {
            Colours(nameof(MaterialFile.Emissive), "emissive (linear, above 1: brighter than white)", 1000);
            Map(nameof(MaterialFile.EmissiveMap), "emissive map");
        }
        if (ui.Section("DEPTH AND DETAIL"))
        {
            Map(nameof(MaterialFile.HeightMap), "height map (r)");
            if (f.HeightMap != null) Number(nameof(MaterialFile.HeightDepth), "deep, m", 0, MaterialFile.MostDepth, .0002f, "0.0000");
            Map(nameof(MaterialFile.FineColorMap), "finer colour map");
            Map(nameof(MaterialFile.FineNormalMap), "finer normal map");
            if (f.FineColorMap != null || f.FineNormalMap != null) Number(nameof(MaterialFile.FineStrength), "their strength", 0, 1, .005f);
        }
        if (ui.Section("CLEARCOAT"))
        {
            Number(nameof(MaterialFile.Clearcoat), "clearcoat", 0, 1, .005f);
            if (f.Clearcoat > 0) Number(nameof(MaterialFile.ClearcoatRoughness), "its roughness", 0, 1, .005f);
        }
        if (ui.Section("PACKED BY THE IMPORT"))
        {
            if (f.ReliefMap != null || f.DetailMap != null) ui.Paragraph("Drawn in place of the normal, roughness, metal, occlusion and height maps and their factors. Clear both to use those.", EditorUi.Amber);
            Map(nameof(MaterialFile.ReliefMap), "relief map");
            Map(nameof(MaterialFile.DetailMap), "detail map");
        }
        if (ui.Section("AN EFFECT OF ITS OWN")) Own(f);
        if (ui.Section("USED BY")) UsedBy();
    }

    void ParentOf(MaterialFile f)
    {
        if (!ui.Fold("material parent", f.Parent.Length > 0 ? "made from " + Short(f.Parent) : "made from no other")) return;
        if (f.Parent.Length > 0)
        {
            ui.Columns(2);
            string parent = f.Parent;
            if (ui.Button("OPEN IT", help: parent)) { Open(parent); throw stop; }
            if (ui.Button("LEAVE IT", help: "Made from no other; what came from it goes")) { document.SetParent(""); throw stop; }
        }
        ui.Text("material parent search", ref parentSearch, "search materials");
        int count = 0;
        foreach (string one in Names)
        {
            if (one.Equals(document.Name, StringComparison.OrdinalIgnoreCase) || !one.Contains(parentSearch.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (++count > 40) { ui.Label("more: search for them"); break; }
            if (ui.Item(Short(one), one == f.Parent, help: "Make it from this one: what is amber stays, the rest comes from there")) { document.SetParent(one); changed = false; throw stop; }
        }
    }

    void Number(string field, string label, float least, float most, float step, string format = "0.###")
    {
        Back(field);
        float v = (float)fields[field].GetValue(document.File);
        if (ui.Number(document.Name + field, label, ref v, step, least, most, format, Ink(field))) { fields[field].SetValue(document.File, v); changed = true; }
    }

    void Toggle(string field, string label, string help)
    {
        Back(field);
        bool on = (bool)fields[field].GetValue(document.File);
        if (ui.Toggle(label, on, help, document.Changed.Contains(field))) { fields[field].SetValue(document.File, !on); changed = true; }
    }

    void Choice(string field, Enum now, int across)
    {
        Back(field);
        ui.Label(field.ToLowerInvariant(), Ink(field));
        var all = Enum.GetValues(now.GetType());
        for (int i = 0; i < all.Length; i++)
        {
            if (i % across == 0) ui.Columns(across);
            var one = (Enum)all.GetValue(i);
            if (ui.Button(one.ToString().ToUpperInvariant(), one.Equals(now))) { fields[field].SetValue(document.File, one); changed = true; }
        }
    }

    void Colours(string field, string label, float most)
    {
        Back(field, 3);
        ui.Label(label, Ink(field));
        object value = fields[field].GetValue(document.File);
        var v = value is N.Vector4 four ? four : new N.Vector4((N.Vector3)value, 1);
        int cells = value is N.Vector4 ? 4 : 3;
        // (the tint is of the colour as it is shown already)
        float Shown(float x) => field == nameof(MaterialFile.Tint) ? x : MathF.Pow(Math.Max(0, x), 1 / 2.2f);
        ui.Strip([new Color(Shown(v.X), Shown(v.Y), Shown(v.Z), 1)]);
        if (!Numbers(document.Name + field, ref v, cells, 0, most, "RGBA", most > 100 ? .02f : .004f)) return;
        fields[field].SetValue(document.File, cells == 4 ? v : new N.Vector3(v.X, v.Y, v.Z));
        changed = true;
    }

    bool Numbers(string id, ref N.Vector4 v, int cells, float least, float most, string letters, float step)
    {
        bool any = false;
        if (cells > 1) ui.Columns(cells);
        for (int i = 0; i < cells; i++)
        {
            float x = v[i];
            // (alpha is a share)
            if (!ui.Number(id + "." + i, cells > 1 ? letters[i].ToString() : "", ref x, step, least, letters == "RGBA" && i == 3 ? 1 : most, "0.###")) continue;
            v[i] = x; any = true;
        }
        return any;
    }

    void Map(string field, string label)
    {
        Back(field);
        var map = (MaterialTexture)fields[field].GetValue(document.File);
        bool there = map != null && File.Exists(Path.Combine(project.Content, map.Texture));
        ui.Label(map == null ? label + ": none" : there ? label : label + ": no such file", map != null && !there ? EditorUi.Red : Ink(field));
        if (map != null && there && pictures.Of(Path.Combine(project.Content, map.Texture)) is { } small) ui.Picture(small, ui.Row * 3);
        if (!ui.Fold("material map " + field, map == null ? "choose one" : Path.GetFileName(map.Texture))) return;
        string id = document.Name + field;
        if (map != null)
        {
            string file = map.Texture;
            if (ui.Text(id + " file", ref file, "Textures/name.btex", clears: false)) { map.Texture = file; changed = true; }
            float su = map.Scale.X, sv = map.Scale.Y, ou = map.Offset.X, ov = map.Offset.Y, turn = map.Rotation * 180 / MathF.PI;
            ui.Columns(2);
            bool any = ui.Number(id + "su", "times U", ref su, .01f, -1000, 1000, "0.###");
            any |= ui.Number(id + "sv", "times V", ref sv, .01f, -1000, 1000, "0.###");
            any |= ui.Number(id + "ou", "shift U", ref ou, .002f, -1000, 1000, "0.###");
            any |= ui.Number(id + "ov", "shift V", ref ov, .002f, -1000, 1000, "0.###");
            any |= ui.Number(id + "turn", "turned", ref turn, .5f, -360, 360, "0.#");
            if (any) { map.Scale = new(su, sv); map.Offset = new(ou, ov); if (turn != map.Rotation * 180 / MathF.PI) map.Rotation = turn * MathF.PI / 180; changed = true; }
            if (ui.Button("NONE", help: "Without this map")) { fields[field].SetValue(document.File, null); changed = true; return; }
        }
        if (Pick(field, map?.Texture) is not { } chosen) return;
        if (map == null) fields[field].SetValue(document.File, new MaterialTexture { Texture = chosen }); else map.Texture = chosen;
        changed = true;
    }

    /// <summary>The content folder's textures as small pictures; the one clicked, or null.</summary>
    string Pick(string id, string now)
    {
        string wanted = searches.GetValueOrDefault(id, "");
        ui.Text("material pick " + id, ref wanted, "search textures");
        searches[id] = wanted;
        var found = new List<string>();
        bool more = false;
        foreach (string path in project.Assets(".btex"))
        {
            if (!path.Contains(wanted.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (found.Count == 48) { more = true; break; }
            found.Add(path);
        }
        if (found.Count == 0) { ui.Label("no .btex texture by that name"); return null; }
        int clicked = ui.Tiles(found.Count, ui.Row * 4, i => new(pictures.Of(Path.Combine(project.Content, found[i])), "", Path.GetFileNameWithoutExtension(found[i]), found[i] == now, null, found[i]));
        if (more) ui.Label("more: search for them");
        return clicked >= 0 ? found[clicked] : null;
    }

    void Own(MaterialFile f)
    {
        Back(nameof(MaterialFile.Shader));
        if (ui.Fold("material shader", f.Shader.Length > 0 ? f.Shader : "the engine's own"))
        {
            if (ui.Item("the engine's own", f.Shader.Length == 0)) { f.Shader = ""; changed = true; }
            foreach (string path in project.Assets(".cfx"))
                if (!path.EndsWith(".skinned.cfx", StringComparison.OrdinalIgnoreCase) && ui.Item(path, path == f.Shader)) { f.Shader = path; changed = true; }
        }
        if (f.Shader.Length == 0) return;
        var known = picture.Materials.ParametersOf(f.Shader);
        var graph = GraphOf(f.Shader);
        if (graph != null && ui.Button("OPEN ITS GRAPH", help: "The effect is made of a shader graph")) { openGraph(f.Shader[..^4] + ShaderGraphFile.Extension); throw stop; }
        if (known.Count == 0) ui.Label("it has no parameters, or did not load");
        foreach (var one in known)
        {
            MaterialValue given = default;
            bool has = f.Parameters?.TryGetValue(one.Name, out given) == true;
            // (the parent's own value is not a change)
            MaterialValue theirs = default;
            bool parents = document.Parent?.Parameters?.TryGetValue(one.Name, out theirs) == true;
            bool mine = has != parents || has && given != theirs;
            if (mine && ui.RightClickNext()) { document.ResetParameter(one.Name); changed = false; throw stop; }
            var its = graph?.Parameter(one.Name);
            ui.Label(its?.Tooltip != null ? $"{one.Name}: {its.Tooltip}" : one.Name, mine ? EditorUi.Amber : null);
            string id = document.Name + "." + one.Name;
            if (one.Numbers == 0)
            {
                string now = has && given.IsTexture ? given.Texture : "";
                if (now.Length > 0 && pictures.Of(Path.Combine(project.Content, now)) is { } small) ui.Picture(small, ui.Row * 3);
                if (ui.Fold("material own " + one.Name, now.Length > 0 ? Path.GetFileName(now) : "none: white") && Pick("own " + one.Name, now) is { } chosen) Put(f, one.Name, MaterialValue.Of(chosen));
                continue;
            }
            var v = has && !given.IsTexture ? given.Numbers : new N.Vector4(one.Default.X, one.Default.Y, one.Default.Z, one.Default.W);
            float least = its?.Min ?? -1e6f, most = Math.Max(least, its?.Max ?? 1e6f);
            if (its?.Type == GraphType.Color) { static float S(float x) => MathF.Pow(Math.Clamp(x, 0, 1), 1 / 2.2f); ui.Strip([new Color(S(v.X), S(v.Y), S(v.Z), 1f)]); }
            if (Numbers(id, ref v, one.Numbers, least, most, "XYZW", most - least < 100 ? (most - least) / 400 : .005f)) Put(f, one.Name, new MaterialValue(v, one.Numbers, null));
        }
        if (f.Parameters == null) return;
        foreach (string name in f.Parameters.Keys.ToArray())
        {
            if (known.Any(p => p.Name == name)) continue;
            if (ui.Item(name + ": the effect has no such parameter", false, dot: EditorUi.Red, help: "Click: takes it out")) { f.Parameters.Remove(name); if (f.Parameters.Count == 0) f.Parameters = null; changed = true; }
        }
    }

    /// <summary>The graph an effect was made of, for its parameters' ranges and what they do; null: it was written by hand.</summary>
    ShaderGraphFile GraphOf(string shader)
    {
        if (shader == graphShader) return graphFile;
        graphShader = shader; graphFile = null;
        string path = Path.Combine(project.Content, Path.ChangeExtension(shader, null) + ShaderGraphFile.Extension);
        if (File.Exists(path)) Try(() => graphFile = ShaderGraphFile.Load(path));
        return graphFile;
    }
    string graphShader;
    ShaderGraphFile graphFile;

    void Put(MaterialFile f, string name, MaterialValue value)
    {
        (f.Parameters ??= new(StringComparer.Ordinal))[name] = value;
        changed = true;
    }

    void UsedBy()
    {
        if (ui.Button(users == null ? "LOOK FOR THEM" : "LOOK AGAIN", help: "Goes through the materials, model infos, prefabs and scenes on disk")) Try(() => users = MaterialUsers.Of(project, document.Name));
        if (users == null) return;
        if (users.Count == 0) ui.Label("no file names it");
        foreach (string file in users)
        {
            if (!ui.Item(file, false, help: file + "  [click: opens a material or a prefab, shows it on a mesh]")) continue;
            string full = Path.Combine(project.Root, file), name = Path.GetRelativePath(project.Content, full).Replace('\\', '/');
            if (file.EndsWith(MaterialFile.Extension, StringComparison.OrdinalIgnoreCase)) { Open(name); throw stop; }
            if (file.EndsWith(MeshMaterials.Extension, StringComparison.OrdinalIgnoreCase)) Show(name[..^MeshMaterials.Extension.Length] + ".brm");
            else if (file.EndsWith(ModelFile.Extension, StringComparison.OrdinalIgnoreCase))
                Try(() => { if (ModelFile.Load(full).Meshes.FirstOrDefault(m => m.Materials.Contains(document.Name, StringComparer.OrdinalIgnoreCase)) is { } one) Show(one.Mesh); });
            else if (file.EndsWith(PrefabFile.Extension, StringComparison.OrdinalIgnoreCase)) openPrefab(Path.GetRelativePath(project.Prefabs.Folder, full).Replace('\\', '/')[..^PrefabFile.Extension.Length]);
            else say(file + ": open the scene in SCENES (N)", false);
        }

        void Show(string wanted)
        {
            if (meshes.Get(Symbol.Of(wanted)) == null) { say($"{wanted} is not a mesh this shows", true); return; }
            mesh = wanted;
            Frame();
        }
    }

    public void Dispose() => picture.Dispose();
}
