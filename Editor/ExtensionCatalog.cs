using System.Reflection;
using CodexEngine.EditorApi;

namespace CodexEngine.Editor;

/// <summary>An extension or a command that was found, and what it threw last: while there is something, it is not called.</summary>
public sealed class ExtensionEntry
{
    public string Name { get; init; }
    public string Help { get; init; }
    /// <summary>The class, or the class and method of a command.</summary>
    public string From { get; init; }
    public EditorExtension Extension { get; init; }
    /// <summary>A command's.</summary>
    public Action<IEditor> Run { get; init; }
    public Exception Fault { get; private set; }

    /// <summary>Calls into the extension. False when it threw, now or before: it is left alone until <see cref="TryAgain"/>.</summary>
    /// <param name="failed">Told once for each fault.</param>
    public bool Call(Action what, Action<ExtensionEntry> failed)
    {
        if (Fault != null) return false;
        try { what(); return true; }
        // (whatever it is: the editor has unsaved work in it that must not go down with a panel)
        catch (Exception e) { Fault = e; failed?.Invoke(this); return false; }
    }

    public void TryAgain() => Fault = null;
}

/// <summary>
/// The extensions of the project's <c>EditorAssemblies</c>, found by <see cref="EditorExtensionAttribute"/> and <see cref="EditorCommandAttribute"/>.
/// What cannot be loaded or made is a line in <see cref="Problems"/> and never stops the editor.
/// </summary>
public sealed class ExtensionCatalog
{
    public readonly List<ExtensionEntry> Panels = new(), Inspectors = new(), Fields = new(), Gizmos = new(), Commands = new();
    public readonly List<string> Problems = new();
    readonly Dictionary<Type, ExtensionEntry> byComponent = new(), byField = new();
    public bool Any => Panels.Count + Inspectors.Count + Fields.Count + Gizmos.Count + Commands.Count > 0;
    public IEnumerable<ExtensionEntry> All => Panels.Concat(Inspectors).Concat(Fields).Concat(Gizmos).Concat(Commands);

    /// <param name="files">Full paths of built assemblies.</param>
    /// <param name="load">Reads one: the project's way, from memory.</param>
    public ExtensionCatalog(IEnumerable<string> files, Func<string, Assembly> load)
    {
        foreach (string file in files)
        {
            if (!File.Exists(file)) { Problems.Add($"{Path.GetFileName(file)} is not built, so its extensions are not here: {file}"); continue; }
            try { Add(load(file)); }
            catch (Exception e) { Problems.Add($"{Path.GetFileName(file)}: {e.Message}"); }
        }
    }

    public ExtensionCatalog(params Assembly[] assemblies) { foreach (var assembly in assemblies) Add(assembly); }

    void Add(Assembly assembly)
    {
        Type[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e)
        {
            types = e.Types.Where(t => t != null).ToArray();
            Problems.Add($"{assembly.GetName().Name}: {e.LoaderExceptions.FirstOrDefault()?.Message}");
        }
        foreach (var type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
            try
            {
                if (type.GetCustomAttribute<EditorExtensionAttribute>() is { } mark) Make(type, mark);
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    if (method.GetCustomAttribute<EditorCommandAttribute>() is { } command) Command(type, method, command);
            }
            catch (Exception e) { Problems.Add($"{type.FullName}: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}"); }
    }

    void Make(Type type, EditorExtensionAttribute mark)
    {
        if (type.IsAbstract || !type.IsPublic && !type.IsNestedPublic || !typeof(EditorExtension).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null)
        {
            Problems.Add($"{type.FullName} has [EditorExtension] and is no public panel, inspector, field drawer or gizmo with a constructor without parameters");
            return;
        }
        var made = (EditorExtension)Activator.CreateInstance(type);
        var entry = new ExtensionEntry { Name = mark.Name ?? type.Name, Help = mark.Help, From = type.FullName, Extension = made };
        switch (made)
        {
            case EditorPanel: Panels.Add(entry); break;
            case ComponentInspector inspector: Only(byComponent, inspector.Component, entry, Inspectors); break;
            case FieldDrawer drawer: Only(byField, drawer.Marks, entry, Fields); break;
            case ViewGizmo: Gizmos.Add(entry); break;
        }
    }

    void Only(Dictionary<Type, ExtensionEntry> by, Type its, ExtensionEntry entry, List<ExtensionEntry> list)
    {
        if (by.TryAdd(its, entry)) list.Add(entry);
        else Problems.Add($"{entry.From}: {its.Name} is already drawn by {by[its].From}");
    }

    void Command(Type type, MethodInfo method, EditorCommandAttribute mark)
    {
        var takes = method.GetParameters();
        string from = $"{type.FullName}.{method.Name}";
        if (takes.Length > 1 || takes.Length == 1 && takes[0].ParameterType != typeof(IEditor) || method.ReturnType != typeof(void) || method.ContainsGenericParameters)
        {
            Problems.Add($"{from} has [EditorCommand]: it must be a void method that takes an IEditor or nothing");
            return;
        }
        Action<IEditor> run = takes.Length == 1 ? method.CreateDelegate<Action<IEditor>>() : NoEditor(method.CreateDelegate<Action>());
        Commands.Add(new() { Name = mark.Name, Help = mark.Help, From = from, Run = run });
        static Action<IEditor> NoEditor(Action action) => _ => action();
    }

    public ExtensionEntry InspectorOf(Type component) => byComponent.GetValueOrDefault(component);

    /// <summary>What draws a field: for an attribute it has, else for its type.</summary>
    public ExtensionEntry DrawerOf(FieldInfo field)
    {
        if (byField.Count == 0 || field == null) return null;
        foreach (var attribute in field.GetCustomAttributes())
            if (byField.TryGetValue(attribute.GetType(), out var its)) return its;
        return byField.GetValueOrDefault(field.FieldType);
    }
}
