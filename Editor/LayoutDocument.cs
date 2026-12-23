using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CodexEngine.Editor;

/// <summary>What an element's variable holds, as its file has it. <see cref="Text"/> is null for nothing.</summary>
public readonly record struct LayoutValue(string Type, string Text)
{
    public float Number => float.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 0;
    public int Whole => (int)MathF.Round(Number);
    public bool Yes => Text is "true" or "1";

    public static LayoutValue Of(float value) => new("float", MathF.Round(value, 4).ToString(CultureInfo.InvariantCulture));
    public static LayoutValue Of(int value, string type = "int") => new(type, value.ToString(CultureInfo.InvariantCulture));
    public static LayoutValue Of(bool value) => new("bool", value ? "true" : "false");
    public static LayoutValue Of(string value, string type = "string") => new(type, value);
}

/// <summary>One of an element's states; no category: the one it has by default.</summary>
public readonly record struct LayoutState(string Category, string Name)
{
    public static readonly LayoutState Default = new("", "Default");
    public override string ToString() => Category.Length == 0 ? "as it is by default" : $"{Category}: {Name}";
}

public readonly record struct LayoutInstance(string Name, string BaseType, bool Inherited);

/// <summary>
/// An open screen or component of a Gum project: its file as XML, of which only what is edited is touched. Everything else in
/// it, known here or not, is written back as it was read, spacing and line ends too. Steps back and forward are the whole
/// file's text.
/// </summary>
public sealed class LayoutDocument
{
    const int MostSteps = 200;
    static readonly XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";

    /// <summary>The element's name in the project, with folders.</summary>
    public readonly string Name, Path;
    public readonly bool Screen;
    /// <summary>A project's files since version 2 have a variable's name and type as attributes, earlier ones as elements below it.</summary>
    readonly bool attributes;

    XElement root;
    string head = "", tail = "";
    bool returns, mark;
    readonly List<string> undo = new(), redo = new();
    string now, saved;
    bool touched;
    readonly Dictionary<LayoutState, Dictionary<string, XElement>> variables = new();
    readonly List<LayoutInstance> instances = new();

    /// <summary>The instance being edited; null: the element itself.</summary>
    public string Selected;
    /// <summary>The state edits go to.</summary>
    public LayoutState State = LayoutState.Default;
    /// <summary>Goes up with every change.</summary>
    public int Revision { get; private set; }

    /// <param name="text">What it holds in place of its file's contents (changes left unsaved).</param>
    public LayoutDocument(string path, string name, bool screen, bool attributes, string text = null)
    {
        Path = path; Name = name; Screen = screen; this.attributes = attributes;
        saved = Read();
        Take(text ?? saved);
    }

    string Read()
    {
        // (the text without the mark: whether it has one is kept beside it)
        var bytes = File.ReadAllBytes(Path);
        mark = bytes is [0xEF, 0xBB, 0xBF, ..];
        return Encoding.UTF8.GetString(mark ? bytes.AsSpan(3) : bytes);
    }

    void Take(string text)
    {
        XDocument read;
        try { read = XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo); }
        catch (XmlException e) { throw new InvalidDataException($"{Name}: {e.Message}", e); }
        root = read.Root;
        // What stands before and after the element itself is kept as text.
        var at = (IXmlLineInfo)root;
        int start = 0;
        for (int line = 1; line < at.LineNumber; line++) start = text.IndexOf('\n', start) + 1;
        start += at.LinePosition - 2;
        head = text[..start];
        int end = text.LastIndexOf("</" + root.Name.LocalName, StringComparison.Ordinal);
        tail = end < 0 ? "" : text[(text.IndexOf('>', end) + 1)..];
        returns = text.Contains("\r\n");
        now = text;
        touched = false;
        Renew();
        if (Selected != null && !Has(Selected)) Selected = null;
        if (StateOf(State) == null) State = LayoutState.Default;
    }

    void Renew()
    {
        variables.Clear();
        instances.Clear();
        foreach (var e in root.Elements("Instance")) instances.Add(new(Field(e, "Name") ?? "", Field(e, "BaseType") ?? "", Field(e, "DefinedByBase") == "true"));
        Revision++;
    }

    string Write()
    {
        var text = new StringBuilder();
        // (a \r in a value has to be written as a sign of its own, or reading would make it a line's end)
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false, NewLineHandling = NewLineHandling.Entitize, ConformanceLevel = ConformanceLevel.Fragment }))
            root.WriteTo(writer);
        if (returns) text.Replace("\n", "\r\n");
        return head + text + tail;
    }

    // ---------------------------------------------------------------- the steps and the file
    public bool Dirty => touched || now != saved;
    public bool CanUndo => undo.Count > 0 || touched;
    public bool CanRedo => redo.Count > 0;

    void Touch() { touched = true; Revision++; }

    /// <summary>Ends a change: what was touched since the last time is one step back.</summary>
    public void Settle()
    {
        if (!touched) return;
        touched = false;
        var text = Write();
        if (text == now) return;
        undo.Add(now);
        if (undo.Count > MostSteps) undo.RemoveAt(0);
        redo.Clear();
        now = text;
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    void Step(List<string> from, List<string> to)
    {
        Settle();
        if (from.Count == 0) return;
        var text = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(now);
        Take(text);
    }

    /// <summary>The element's text as it stands.</summary>
    public string Now() { Settle(); return now; }
    /// <summary>The same when it differs from the file, else null.</summary>
    public string Pending() { Settle(); return now != saved ? now : null; }

    /// <summary>The file has other contents than those read or written here last (the Gum tool saved it).</summary>
    public bool Outdated => File.Exists(Path) && Read() != saved;

    /// <summary>False: the file changed outside meanwhile, and it was left as it is; <paramref name="force"/> writes over that.</summary>
    public bool Save(bool force)
    {
        Settle();
        if (!force && Outdated) return false;
        var temporary = Path + ".tmp";
        File.WriteAllText(temporary, now, new UTF8Encoding(mark));
        File.Move(temporary, Path, true);
        saved = now;
        return true;
    }

    /// <summary>The file's contents again; undo brings back what was there.</summary>
    public void Reload()
    {
        Settle();
        var text = Read();
        var before = now;
        Take(text);
        if (text != before) { undo.Add(before); redo.Clear(); }
        saved = now;
    }

    // ---------------------------------------------------------------- reading
    /// <summary>A small value of a node, wherever this version of the format has it.</summary>
    internal static string Field(XElement e, string name) => e.Attribute(name)?.Value ?? e.Element(name)?.Value;

    XElement StateOf(LayoutState state)
    {
        if (state.Category.Length == 0) return root.Elements("State").FirstOrDefault();
        foreach (var category in root.Elements("Category"))
            if (Field(category, "Name") == state.Category)
                foreach (var one in category.Elements("State")) if (Field(one, "Name") == state.Name) return one;
        return null;
    }

    Dictionary<string, XElement> Variables(LayoutState state)
    {
        if (variables.TryGetValue(state, out var known)) return known;
        var found = variables[state] = new(StringComparer.Ordinal);
        if (StateOf(state) is { } holds) foreach (var one in holds.Elements("Variable")) if (Field(one, "Name") is { } name) found.TryAdd(name, one);
        return found;
    }

    /// <summary>What the element is made from: a standard one or a component; null for a screen.</summary>
    public string BaseType => Field(root, "BaseType");
    public IReadOnlyList<LayoutInstance> Instances => instances;
    public bool Has(string instance) => instances.Exists(i => i.Name == instance);
    public string BaseOf(string instance) => instance == null ? BaseType : instances.Find(i => i.Name == instance).BaseType;

    /// <summary>Its states by category, the default one first.</summary>
    public IEnumerable<LayoutState> States()
    {
        yield return LayoutState.Default;
        foreach (var category in root.Elements("Category"))
            foreach (var state in category.Elements("State")) yield return new(Field(category, "Name") ?? "", Field(state, "Name") ?? "");
    }

    static string Full(string instance, string variable) => instance == null ? variable : instance + "." + variable;

    /// <summary>What a state sets a variable to; null when it says nothing of it.</summary>
    public LayoutValue? Get(LayoutState state, string instance, string variable)
    {
        if (!Variables(state).TryGetValue(Full(instance, variable), out var e) || Field(e, "SetsValue") == "false") return null;
        var value = e.Element("Value");
        return new LayoutValue(Field(e, "Type") ?? "string", value == null || (string)value.Attribute(xsi + "nil") == "true" ? null : value.Value);
    }

    /// <summary>The variables a state sets on an instance, or on the element itself.</summary>
    public IEnumerable<string> Sets(LayoutState state, string instance)
    {
        foreach (var name in Variables(state).Keys)
        {
            int dot = name.IndexOf('.');
            if (instance == null ? dot < 0 : dot == instance.Length && name.StartsWith(instance, StringComparison.Ordinal))
                if (Get(state, instance, name[(dot + 1)..]) != null) yield return name[(dot + 1)..];
        }
    }

    /// <summary>The names under which a component lets its users set variables of what is inside it, and which those are (Instance.Variable).</summary>
    public IEnumerable<(string As, string Variable, string Type)> Exposed() =>
        from e in Variables(LayoutState.Default) let name = Field(e.Value, "ExposedAsName") where !string.IsNullOrEmpty(name) select (name, e.Key, Field(e.Value, "Type") ?? "string");

    /// <summary>What a component's makers left out of its users' sight.</summary>
    public IEnumerable<string> Hidden() => root.Element("VariablesHiddenFromInstances")?.Elements().Select(e => e.Value) ?? [];

    /// <summary>How many lines of references, lists and files about an instance the file has that are not shown here.</summary>
    public int Others(LayoutState state, string instance) => StateOf(state)?.Elements("VariableList").Count(e => Field(e, "Name") is { } n && Belongs(n, instance)) ?? 0;

    static bool Belongs(string name, string instance)
    {
        int dot = name.IndexOf('.');
        return instance == null ? dot < 0 : dot == instance.Length && name.StartsWith(instance, StringComparison.Ordinal);
    }

    /// <summary>What an instance hangs on, or null: the element itself. A slot of a component (Window.Inner) counts as the component.</summary>
    public string ParentOf(string instance)
    {
        var parent = Get(LayoutState.Default, instance, "Parent")?.Text;
        if (string.IsNullOrEmpty(parent)) return null;
        int dot = parent.IndexOf('.');
        return dot < 0 ? parent : parent[..dot];
    }

    // ---------------------------------------------------------------- changing
    static string KindOf(string type) => type.TrimEnd('?') switch { "float" => "xsd:float", "int" => "xsd:int", "bool" => "xsd:boolean", "string" or "State" => "xsd:string", _ => null };

    /// <summary>Sets a variable in a state, in the place it has there or as its last one.</summary>
    public void Set(LayoutState state, string instance, string variable, LayoutValue value)
    {
        string name = Full(instance, variable);
        var all = Variables(state);
        if (!all.TryGetValue(name, out var e))
        {
            if (StateOf(state) is not { } holds) throw new InvalidOperationException($"{Name} has no state {state}");
            e = attributes ? new XElement("Variable", new XAttribute("Type", value.Type), new XAttribute("Name", name), new XAttribute("SetsValue", "true"))
                : new XElement("Variable", new XElement("Type", value.Type), new XElement("Name", name), new XElement("SetsValue", "true"));
            var after = holds.Elements("Variable").LastOrDefault();
            if (after != null) After(after, e); else if (holds.Elements("Name").FirstOrDefault() is { } title) After(title, e); else First(holds, e);
            Lay(e);
            all[name] = e;
        }
        else if (Get(state, instance, variable) is { } old && old.Text == value.Text) return;
        if (e.Attribute("SetsValue") is { } sets) sets.Value = "true"; else if (e.Element("SetsValue") is { } below) below.Value = "true";
        if (value.Text == null) { if (e.Element("Value") is { } gone) Take(gone); }
        else
        {
            // (an enum's value or a state's: a number is one, words are the other)
            string type = KindOf(Field(e, "Type") ?? value.Type) ?? (int.TryParse(value.Text, out _) ? "xsd:int" : "xsd:string");
            var holds = e.Element("Value");
            if (holds == null) { holds = new XElement("Value"); if (e.Elements().LastOrDefault() is { } last) After(last, holds); else First(e, holds); }
            holds.Attribute(xsi + "nil")?.Remove();
            holds.SetAttributeValue(xsi + "type", type);
            holds.Value = value.Text;
        }
        Touch();
    }

    /// <summary>Takes a variable out of a state: it is again what it is without it.</summary>
    public void Unset(LayoutState state, string instance, string variable)
    {
        string name = Full(instance, variable);
        if (Get(state, instance, variable) == null) return;
        var e = Variables(state)[name];
        if (!string.IsNullOrEmpty(Field(e, "ExposedAsName")))
        {
            // (one the component's users set stays named)
            if (e.Element("Value") is { } value) Take(value);
            if (attributes) e.SetAttributeValue("SetsValue", "false"); else e.SetElementValue("SetsValue", "false");
        }
        else { Take(e); Variables(state).Remove(name); }
        Touch();
    }

    /// <summary>Adds an instance as the last, over the others, and selects it.</summary>
    public string Add(string baseType, string parent)
    {
        string plain = baseType[(baseType.LastIndexOf('/') + 1)..] + "Instance", name = plain;
        for (int n = 1; Has(name); n++) name = plain + n;
        bool own = root.Elements("Instance").FirstOrDefault() is { } first ? first.Attribute("Name") != null : attributes;
        var e = own
            ? new XElement("Instance", new XAttribute("Name", name), new XAttribute("BaseType", baseType))
            : new XElement("Instance", new XElement("Name", name), new XElement("BaseType", baseType));
        var after = root.Elements("Instance").LastOrDefault() ?? root.Elements("Category").LastOrDefault() ?? root.Elements("State").LastOrDefault();
        if (after != null) After(after, e); else First(root, e);
        Lay(e);
        Renew();
        if (parent != null) Set(LayoutState.Default, name, "Parent", LayoutValue.Of(parent));
        Touch();
        Selected = name;
        return name;
    }

    /// <summary>Why an instance cannot be deleted, or null.</summary>
    public string Kept(string instance) => instance == null ? "the element itself: delete it in the Gum tool" : instances.Find(i => i.Name == instance).Inherited ? "it comes from what this is made from"
        : instances.Find(i => i.Name != instance && ParentOf(i.Name) == instance) is { Name: { } child } ? $"{child} hangs on it: delete or move that first" : null;

    /// <summary>Deletes an instance and all its states say of it.</summary>
    public void Delete(string instance)
    {
        if (Kept(instance) is { } why) throw new InvalidOperationException(why);
        foreach (var state in root.Descendants("State").ToArray())
            foreach (var e in state.Elements().Where(e => e.Name.LocalName is "Variable" or "VariableList" && Field(e, "Name") is { } n && Belongs(n, instance)).ToArray()) Take(e);
        Take(root.Elements("Instance").First(e => Field(e, "Name") == instance));
        if (Selected == instance) Selected = null;
        Renew();
        Touch();
    }

    /// <summary>Moves an instance among those that hang on the same thing: later ones are drawn over earlier ones, and stand after them in a stack.</summary>
    public bool Move(string instance, int by)
    {
        var beside = instances.Where(i => ParentOf(i.Name) == ParentOf(instance)).Select(i => i.Name).ToList();
        int at = beside.IndexOf(instance), to = at + by;
        if (at < 0 || to < 0 || to >= beside.Count) return false;
        var a = root.Elements("Instance").First(e => Field(e, "Name") == instance);
        var b = root.Elements("Instance").First(e => Field(e, "Name") == beside[to]);
        var copy = new XElement(a);
        a.ReplaceWith(new XElement(b));
        b.ReplaceWith(copy);
        Renew();
        Touch();
        return true;
    }

    // ---------------------------------------------------------------- lines and their indents
    static string Indent(XElement e) => e.PreviousNode is XText { Value: var space } && space.LastIndexOf('\n') is >= 0 and var at ? space[at..] : null;

    static void After(XElement e, XElement added)
    {
        if (Indent(e) is { } space) e.AddAfterSelf(new XText(space), added); else e.AddAfterSelf(added);
    }

    static void First(XElement parent, XElement added)
    {
        if (parent.Elements().FirstOrDefault() is { } first)
        {
            first.AddBeforeSelf(added);
            if (Indent(added) is { } line) first.AddBeforeSelf(new XText(line));
            return;
        }
        if (Indent(parent) is not { } space) { parent.Add(added); return; }
        parent.RemoveNodes();
        parent.Add(new XText(space + "  "), added, new XText(space));
    }

    /// <summary>Puts a new node's own below it, each on a line.</summary>
    static void Lay(XElement e)
    {
        if (Indent(e) is not { } space || !e.HasElements) return;
        foreach (var one in e.Elements().ToArray()) one.AddBeforeSelf(new XText(space + "  "));
        e.Add(new XText(space));
    }

    /// <summary>Takes a node out with its line; a parent left with nothing is closed.</summary>
    static void Take(XElement e)
    {
        var parent = e.Parent;
        if (e.PreviousNode is XText space && string.IsNullOrWhiteSpace(space.Value)) space.Remove();
        e.Remove();
        if (!parent.HasElements && string.IsNullOrWhiteSpace(parent.Value)) parent.RemoveNodes();
    }
}
