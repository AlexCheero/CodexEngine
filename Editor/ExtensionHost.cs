using System.Text.Json;
using CodexECS;
using CodexEngine.Diagnostics;
using CodexEngine.EditorApi;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

/// <summary>Runs the extensions of the project's <c>EditorAssemblies</c> (Docs/Editor.md, "Extensions"): what they see of the editor, and a guard round each call.</summary>
public sealed class ExtensionHost : IEditor
{
    readonly EditorProject project;
    readonly EditorUi ui;
    readonly Action<string, bool> say;
    readonly Func<EntityDocument> current;
    readonly Action<string> openPrefab;
    readonly DebugShapes shapes = new();
    readonly Controls controls;
    EntityDocument shownBy;
    OpenDocument shown;

    public readonly ExtensionCatalog Catalog;

    /// <param name="current">The document edited last, or null.</param>
    public ExtensionHost(EditorProject project, EditorUi ui, Action<string, bool> say, Func<EntityDocument> current, Action<string> openPrefab)
    {
        this.project = project; this.ui = ui; this.say = say; this.current = current; this.openPrefab = openPrefab;
        controls = new(ui);
        Catalog = new(project.EditorAssemblies, EditorProject.LoadOnce);
        foreach (string line in Catalog.Problems) say("extensions: " + line, true);
    }

    void Failed(ExtensionEntry entry) => say($"{entry.Name} failed and is off until TOOLS (K), TRY AGAIN: {entry.Fault.Message}", true);

    /// <summary>Lays out one extension's controls. What it threw is shown in their place.</summary>
    bool Guard(ExtensionEntry entry, string id, Action what)
    {
        controls.Id = id;
        bool well = entry.Call(what, Failed);
        // (it may have stopped in the middle of a row)
        ui.Columns(0);
        if (!well) ui.Label($"{entry.Name} is off: {entry.Fault.Message}", EditorUi.Red);
        return well;
    }

    // ---------------------------------------------------------------- the kinds
    public void DrawPanel(ExtensionEntry entry) => Guard(entry, entry.From, () => ((EditorPanel)entry.Extension).Draw(this, controls));

    public void Run(ExtensionEntry command) => command.Call(() => command.Run(this), Failed);

    /// <summary>The panels that stand below the inspector. Returns what they leave of its place.</summary>
    public Rectangle Beside(Rectangle at)
    {
        int count = Catalog.Panels.Count(p => ((EditorPanel)p.Extension).Beside);
        if (count == 0 || current() == null) return at;
        int height = at.Height * 2 / 5;
        ui.BeginPanel("beside", new Rectangle(at.X, at.Bottom - height, at.Width, height));
        foreach (var entry in Catalog.Panels) if (((EditorPanel)entry.Extension).Beside && ui.Section(entry.Name, help: entry.Help ?? entry.From)) DrawPanel(entry);
        ui.EndPanel();
        return new(at.X, at.Y, at.Width, at.Height - height);
    }

    /// <summary>A component's own controls. True when they changed it.</summary>
    /// <param name="fields">Its fields are to follow.</param>
    public bool Inspect(string id, int entity, Type component, ref object value, out bool fields)
    {
        fields = true;
        if (Catalog.InspectorOf(component) is not { } entry) return false;
        var inspector = (ComponentInspector)entry.Extension;
        bool changed = false;
        object its = value;
        if (!Guard(entry, id, () => { changed = inspector.DrawBoxed(this, controls, entity, ref its); })) return false;
        bool follow = true;
        entry.Call(() => follow = inspector.ShowsFields, Failed);
        fields = follow;
        value = its;
        return changed;
    }

    /// <summary>A field's own control. False when none draws it, and then the editor does.</summary>
    public bool Field(string id, string label, System.Reflection.FieldInfo field, ref object value, out bool changed)
    {
        changed = false;
        if (Catalog.DrawerOf(field) is not { Fault: null } entry) return false;
        object its = value;
        bool any = false;
        if (!Guard(entry, id, () => any = ((FieldDrawer)entry.Extension).Draw(controls, label, field, ref its))) return true;
        // (another type would not go into the field)
        if (any && its?.GetType() == value.GetType()) { value = its; changed = true; }
        return true;
    }

    /// <summary>Draws the gizmos of the entities shown.</summary>
    /// <param name="all">Those of every entity, not only of the picked ones.</param>
    public void Gizmos(EditorView view, EntityDocument document, HashSet<int> picked, bool all)
    {
        foreach (var entry in Catalog.Gizmos)
        {
            var gizmo = (ViewGizmo)entry.Extension;
            entry.Call(() => { foreach (int id in document.Shown()) if (all || picked.Contains(id)) gizmo.DrawOf(this, shapes, document.World, id, picked.Contains(id)); }, Failed);
        }
        foreach (ref readonly var line in shapes.Lines) view.Line(line.A, line.B, ColorOf(line.Color), line.OnTop);
        foreach (ref readonly var label in shapes.Labels) view.Word(label.At, label.Text, ColorOf(label.Color));
        shapes.Clear();
    }

    static Color ColorOf(DebugColor c) => new(c.R, c.G, c.B, c.A);

    // ---------------------------------------------------------------- what they see of the editor
    public string ProjectName => project.Name;
    public string Root => project.Root;
    public string Content => project.Content;
    public ComponentCatalog Components => project.Components;
    public PrefabLibrary Prefabs => project.Prefabs;
    public void Say(string line, bool bad = false) => say(line ?? "", bad);
    public void OpenPrefab(string key)
    {
        if (!project.Prefabs.Has(key)) throw new InvalidOperationException($"no prefab {key}");
        openPrefab(key);
    }

    public IEditorDocument Document
    {
        get
        {
            var now = current();
            if (now != shownBy) { shownBy = now; shown = now == null ? null : new OpenDocument(this, now); }
            return shown;
        }
    }

    static readonly JsonSerializerOptions KeptJson = new() { IncludeFields = true, WriteIndented = true };
    string KeptFile(string name) => Path.Combine(project.Root, ".codex", "extensions", string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + ".json");
    public T Kept<T>(string name) where T : new()
    {
        string file = KeptFile(name);
        return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), KeptJson) ?? new T() : new T();
    }
    public void Keep<T>(string name, T value)
    {
        string file = KeptFile(name);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, JsonSerializer.Serialize(value, KeptJson));
    }

    sealed class OpenDocument(ExtensionHost host, EntityDocument its) : IEditorDocument
    {
        public string Key => its.Key;
        public bool IsScene => its is SceneDocument;
        public EcsWorld World => its.World;
        public int Root => its.Root;
        public int Selected => its.Find(its.Selected);
        public IReadOnlyList<int> Picked => its.Picked();
        public IEnumerable<int> All() => its.All();
        public string TitleOf(int entity) => its.Title(entity);
        public void Select(int entity) => its.Selected = its.NodeOf(entity).Path;

        /// <summary>Whether it may be changed; if not, that is said: it is no fault of the extension's.</summary>
        bool Free(int entity)
        {
            if (its.Locked(entity) is not { } why) return true;
            host.Say($"{its.Title(entity)}: {why}", bad: true);
            return false;
        }
        ComponentType Of<T>() => host.Components.Types.FirstOrDefault(t => t.Type == typeof(T)) ?? throw new InvalidOperationException($"{typeof(T).Name} is not among the components a prefab holds (codex.project.json: Assemblies), so it would not be saved");
        public void Set<T>(int entity, in T value) where T : struct, IComponent { var type = Of<T>(); if (Free(entity)) its.Set(entity, type, value); }
        public void Remove<T>(int entity) where T : struct, IComponent { var type = Of<T>(); if (type.Have(its.World, entity) && Free(entity)) its.Remove(entity, type); }
        public int Add(int parent, string prefab = null)
        {
            if (!Free(parent)) return 0;
            its.AddChild(parent, prefab);
            return Selected;
        }
    }

    /// <summary>The editor's controls under the names the contract has. Boxes are told apart by the extension and their own label.</summary>
    sealed class Controls(EditorUi ui) : IEditorControls
    {
        public string Id = "";
        static Color? Of(DebugColor? c) => c is { } its ? ColorOf(its) : null;
        public bool Typing => ui.Typing;
        public void Label(string text, DebugColor? color = null) => ui.Label(text ?? "", Of(color));
        public void Paragraph(string text, DebugColor? color = null) => ui.Paragraph(text ?? "", Of(color));
        public void Space() => ui.Space();
        public void Columns(int count) => ui.Columns(Math.Clamp(count, 0, 32));
        public bool Section(string title, string help = null) => ui.Section(title, help: help);
        public bool Fold(string label) => ui.Fold(Id + "#" + label, label);
        public bool Button(string label, string help = null, bool on = false, bool enabled = true) => ui.Button(label, on, help, enabled: enabled);
        public bool Item(string text, bool selected = false, string help = null) => ui.Item(text, selected, help: help);
        public bool Toggle(string label, ref bool value, string help = null)
        {
            if (!ui.Toggle(label, value, help)) return false;
            value = !value;
            return true;
        }
        public bool Text(string hint, ref string value) { value ??= ""; return ui.Text(Id + "#" + hint, ref value, hint, clears: false); }
        public bool Number(string label, ref float value, float min = -1e6f, float max = 1e6f, float step = .01f, string help = null) =>
            ui.Number(Id + "#" + label, label, ref value, step, min, max, "0.###", help: help);
    }
}
