using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace CodexEngine.Editor;

/// <summary>
/// A game's Gum project (<c>.gumx</c>) as the editor needs it: which screens and components there are and where, what each is
/// made from, and so what a variable is where a file says nothing of it. Only read; the elements are edited by
/// <see cref="LayoutDocument"/>s.
/// </summary>
public sealed class LayoutProject
{
    /// <summary>The canvas screens are laid out on.</summary>
    public readonly float Width = 800, Height = 600;
    public readonly string File, Folder;
    public readonly IReadOnlyList<string> Screens, Components;
    readonly Dictionary<string, string> links = new(StringComparer.Ordinal);
    readonly bool attributes;
    /// <summary>Those read for what they are made from, by name; one that is open for editing goes before its file.</summary>
    readonly Dictionary<string, LayoutDocument> read = new(StringComparer.Ordinal);
    readonly Func<string, LayoutDocument> open;

    /// <param name="open">The component of a name that is open with changes, or null.</param>
    public LayoutProject(string file, Func<string, LayoutDocument> open = null)
    {
        File = Path.GetFullPath(file);
        Folder = Path.GetDirectoryName(File);
        this.open = open;
        XElement root;
        try { root = XDocument.Load(File).Root; }
        catch (XmlException e) { throw new InvalidDataException($"{File}: {e.Message}", e); }
        if (root.Name.LocalName != "GumProjectSave") throw new InvalidDataException($"{File} is no Gum project");
        float Number(string name, float otherwise) => float.TryParse(root.Element(name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) && f > 0 ? f : otherwise;
        Width = Number("DefaultCanvasWidth", Width); Height = Number("DefaultCanvasHeight", Height);
        attributes = Number("Version", 1) >= 2;
        List<string> Named(string reference)
        {
            var names = new List<string>();
            foreach (var one in root.Elements(reference))
            {
                if (LayoutDocument.Field(one, "Name") is not { Length: > 0 } name) continue;
                names.Add(name);
                if (LayoutDocument.Field(one, "Link") is { Length: > 0 } link) links[reference + name] = link;
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }
        Screens = Named("ScreenReference"); Components = Named("ComponentReference"); Named("StandardElementReference");
    }

    string PathOf(string reference, string folder, string name, string extension)
    {
        string own = Path.Combine(Folder, folder, name.Replace('/', Path.DirectorySeparatorChar) + extension);
        return links.TryGetValue(reference + name, out var link) && Path.Combine(Folder, link) is var there && System.IO.File.Exists(there) ? there : own;
    }

    public string PathOf(bool screen, string name) => screen ? PathOf("ScreenReference", "Screens", name, ".gusx") : PathOf("ComponentReference", "Components", name, ".gucx");

    public LayoutDocument Open(bool screen, string name, string text = null)
    {
        string path = PathOf(screen, name);
        if (!System.IO.File.Exists(path)) throw new FileNotFoundException($"the project names {name}, and there is no {path}");
        return new LayoutDocument(path, name, screen, attributes, text);
    }

    /// <summary>Forgets what was read, files being changed.</summary>
    public void Renew() => read.Clear();

    /// <summary>The component or standard element of a name, or null.</summary>
    public LayoutDocument Base(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (open?.Invoke(name) is { } edited) return edited;
        if (read.TryGetValue(name, out var known)) return known;
        string path = PathOf(false, name);
        if (!System.IO.File.Exists(path)) path = PathOf("StandardElementReference", "Standards", name, ".gutx");
        return read[name] = System.IO.File.Exists(path) ? new LayoutDocument(path, name, false, attributes) : null;
    }

    /// <summary>The standard element an instance is made from in the end: Text, Sprite, Container...</summary>
    public string Standard(string baseType)
    {
        for (int i = 0; i < 16; i++)
        {
            if (Base(baseType) is not { BaseType: { Length: > 0 } next }) break;
            baseType = next;
        }
        return baseType;
    }

    /// <summary>
    /// What a variable is in a state: as set there, else by default, else as what the thing is made from has it. Null when
    /// none says. Not counted in: what references (Color = Styles.Primary) and states set on the way give it.
    /// </summary>
    public LayoutValue? Effective(LayoutDocument document, LayoutState state, string instance, string variable, int deep = 0)
    {
        if (document.Get(state, instance, variable) is { } own) return own;
        if (document.Get(LayoutState.Default, instance, variable) is { } usual) return usual;
        if (deep > 16) return null;
        // (an instance that comes from what the element is made from is set there too)
        if (instance != null && Base(document.BaseType) is { } below && below.Has(instance) && Effective(below, LayoutState.Default, instance, variable, deep + 1) is { } inherited) return inherited;
        if (Base(document.BaseOf(instance)) is not { } made) return null;
        foreach (var (name, inside, _) in made.Exposed())
            if (name == variable && inside.IndexOf('.') is > 0 and var dot) return Effective(made, LayoutState.Default, inside[..dot], inside[(dot + 1)..], deep + 1);
        return Effective(made, LayoutState.Default, null, variable, deep + 1);
    }

    /// <summary>The variables something made from an element has: those it lets its users set, its states, and its standard element's own.</summary>
    public List<(string Name, string Type)> VariablesOf(string baseType)
    {
        var found = new List<(string Name, string Type)>();
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        void Add(string name, string type) { if (!hidden.Contains(name) && !found.Exists(f => f.Name == name)) found.Add((name, type)); }
        for (int i = 0; i < 16 && Base(baseType) is { } made; i++)
        {
            foreach (var name in made.Hidden()) hidden.Add(name);
            foreach (var (name, _, type) in made.Exposed()) Add(name, type);
            foreach (var category in made.States().Select(s => s.Category).Distinct()) if (category.Length > 0) Add(category + "State", category);
            if (string.IsNullOrEmpty(made.BaseType)) foreach (var name in made.Sets(LayoutState.Default, null)) if (name != "State") Add(name, made.Get(LayoutState.Default, null, name)?.Type ?? "string");
            baseType = made.BaseType;
        }
        return found;
    }

    /// <summary>The states of a category an element or what it is made from has.</summary>
    public List<string> StatesOf(string baseType, string category)
    {
        for (int i = 0; i < 16 && Base(baseType) is { } made; i++)
        {
            var states = made.States().Where(s => s.Category == category).Select(s => s.Name).ToList();
            if (states.Count > 0) return states;
            baseType = made.BaseType;
        }
        return [];
    }
}
