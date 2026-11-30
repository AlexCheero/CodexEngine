using Gum.Forms.Controls;
using Gum.Wireframe;
using Microsoft.Xna.Framework;

namespace CodexEngine.Ui;

/// <summary>
/// A shown screen. Lookups by name are cached; after a hot reload the cache is dropped and <see cref="Rebound"/> asks the
/// presenters to fetch their references again (they keep none across it).
/// </summary>
public sealed class UiScreen
{
    readonly UiHost host;
    readonly Dictionary<string, object> found = new();

    internal UiScreen(UiHost host, string name, GraphicalUiElement root, bool modal)
    {
        this.host = host;
        Name = name;
        Root = root;
        Modal = modal;
    }

    public string Name { get; }
    public GraphicalUiElement Root { get; private set; }
    public bool Modal { get; }
    /// <summary>Fetch your <see cref="Visual{T}"/> and <see cref="Control{T}"/> references again.</summary>
    public event Action Rebound;

    /// <summary>A visual by dotted path ("Weapon.Name"); throws naming the screen and the path when it is missing.</summary>
    public T Visual<T>(string path) where T : GraphicalUiElement
    {
        if (found.TryGetValue(path, out var hit)) return Cast<T>(hit, path);
        var element = Find(path) ?? throw new KeyNotFoundException($"UI screen '{Name}' has no element '{path}'");
        found[path] = element;
        return Cast<T>(element, path);
    }

    /// <summary>A Forms control by dotted path; throws naming the screen and the path when it is missing.</summary>
    public T Control<T>(string path) where T : FrameworkElement
    {
        if (found.TryGetValue(path + "#control", out var hit)) return Cast<T>(hit, path);
        var element = Find(path) ?? throw new KeyNotFoundException($"UI screen '{Name}' has no control '{path}'");
        var control = (element as InteractiveGue)?.FormsControlAsObject as FrameworkElement
            ?? throw new InvalidCastException($"UI screen '{Name}': '{path}' is a {element.GetType().Name}, not a Forms control");
        found[path + "#control"] = control;
        return Cast<T>(control, path);
    }

    /// <summary>Whether the path names an element of this screen (for checks and optional parts).</summary>
    public bool Has(string path) => found.ContainsKey(path) || Find(path) != null;

    /// <summary>The pixel rectangle of a named placeholder, for content the game draws itself.</summary>
    public UiRegion Region(string path)
    {
        var e = Visual<GraphicalUiElement>(path);
        return new UiRegion(host.ToPixels(e.AbsoluteLeft, e.AbsoluteTop, e.AbsoluteWidth, e.AbsoluteHeight), e.AbsoluteVisible);
    }

    GraphicalUiElement Find(string path) => Root.GetGraphicalUiElementByName(path);

    T Cast<T>(object value, string path) where T : class =>
        value as T ?? throw new InvalidCastException($"UI screen '{Name}': '{path}' is a {value.GetType().Name}, not a {typeof(T).Name}");

    internal void Replace(GraphicalUiElement root) { Root = root; found.Clear(); }
    internal void RaiseRebound() => Rebound?.Invoke();
}
