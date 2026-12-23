using System.Reflection;
using CodexECS;
using CodexEngine.Diagnostics;

namespace CodexEngine.EditorApi;

/// <summary>
/// On a public class with a constructor without parameters that is one of the kinds below: the editor makes one of it when it starts. The
/// assembly is named under <c>EditorAssemblies</c> in codex.project.json. Whatever an extension throws stops that extension alone, until it
/// is told to try again.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EditorExtensionAttribute : Attribute
{
    /// <summary>What it is called in the editor; else the class's name.</summary>
    public string Name { get; init; }
    public string Help { get; init; }
}

/// <summary>On a public static method of any class, taking an <see cref="IEditor"/> or nothing: a command under TOOLS.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class EditorCommandAttribute(string name) : Attribute
{
    public string Name => name;
    public string Help { get; init; }
}

/// <summary>What all kinds of extensions are.</summary>
public abstract class EditorExtension
{
    private protected EditorExtension() { }
}

/// <summary>A panel of controls: a page under TOOLS, or beside the open prefab or scene.</summary>
public abstract class EditorPanel : EditorExtension
{
    /// <summary>It stands below the inspector while a prefab or a scene is open; else it is a page under TOOLS.</summary>
    public virtual bool Beside => false;
    /// <summary>Every frame it is in sight: lays out its controls and does what they say.</summary>
    public abstract void Draw(IEditor editor, IEditorControls ui);
}

/// <summary>What the editor calls of a <see cref="ComponentInspector{T}"/>.</summary>
public abstract class ComponentInspector : EditorExtension
{
    private protected ComponentInspector() { }
    /// <summary>The fields follow as they would without it. False: it shows all there is to show.</summary>
    public virtual bool ShowsFields => true;
    internal abstract Type Component { get; }
    internal abstract bool DrawBoxed(IEditor editor, IEditorControls ui, int entity, ref object value);
}

/// <summary>Controls of its own for a component in the inspector, over the ones the editor makes from its fields.</summary>
public abstract class ComponentInspector<T> : ComponentInspector where T : struct, IComponent
{
    /// <summary>True when it changed <paramref name="value"/>: the editor then writes it, as a step of undo.</summary>
    /// <param name="entity">In the open document's world. It is only looked at here.</param>
    public abstract bool Draw(IEditor editor, IEditorControls ui, int entity, ref T value);

    internal sealed override Type Component => typeof(T);
    internal sealed override bool DrawBoxed(IEditor editor, IEditorControls ui, int entity, ref object value)
    {
        var its = (T)value;
        if (!Draw(editor, ui, entity, ref its)) return false;
        value = its;
        return true;
    }
}

/// <summary>What the editor calls of a <see cref="FieldDrawer{T}"/>.</summary>
public abstract class FieldDrawer : EditorExtension
{
    private protected FieldDrawer() { }
    internal abstract Type Marks { get; }
    /// <summary>A control for one field, in place of the editor's. True when it changed <paramref name="value"/>, which keeps its type.</summary>
    /// <param name="label">The field's name, as the editor would show it.</param>
    /// <param name="field">For its attributes.</param>
    public abstract bool Draw(IEditorControls ui, string label, FieldInfo field, ref object value);
}

/// <summary>A control for every component field that is a <typeparamref name="T"/>, or when that is an attribute, for every field that has it.</summary>
public abstract class FieldDrawer<T> : FieldDrawer
{
    internal sealed override Type Marks => typeof(T);
}

/// <summary>What the editor calls of a <see cref="ViewGizmo{T}"/>.</summary>
public abstract class ViewGizmo : EditorExtension
{
    private protected ViewGizmo() { }
    internal abstract Type Component { get; }
    internal abstract void DrawOf(IEditor editor, DebugShapes shapes, EcsWorld world, int entity, bool selected);
}

/// <summary>Lines and words in the 3D view for every entity with a component.</summary>
public abstract class ViewGizmo<T> : ViewGizmo where T : struct, IComponent
{
    /// <param name="shapes">Takes the lines of this frame; seconds given to it mean nothing here.</param>
    /// <param name="entity">In the open document's world, where its WorldTransform is current.</param>
    public abstract void Draw(IEditor editor, DebugShapes shapes, int entity, in T value, bool selected);

    internal sealed override Type Component => typeof(T);
    internal sealed override void DrawOf(IEditor editor, DebugShapes shapes, EcsWorld world, int entity, bool selected)
    {
        if (!world.Have<T>(entity)) return;
        // (a tag has no storage to look into)
        if (ComponentMeta<T>.IsTag) { T nothing = default; Draw(editor, shapes, entity, in nothing, selected); }
        else Draw(editor, shapes, entity, in world.Get<T>(entity), selected);
    }
}
