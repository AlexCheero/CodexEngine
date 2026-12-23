using CodexECS;
using CodexEngine.Diagnostics;
using CodexEngine.Editor;
using CodexEngine.EditorApi;

namespace CodexEngine.Tests;

public struct ExtendedThing : IComponent { public float Size; [ExtendedMark] public int Marked; }
[AttributeUsage(AttributeTargets.Field)] public sealed class ExtendedMarkAttribute : Attribute { }

[EditorExtension(Name = "Counter", Help = "counts")]
public sealed class CounterPanel : EditorPanel
{
    public int Calls;
    public override void Draw(IEditor editor, IEditorControls ui) { if (++Calls == 2) throw new InvalidOperationException("twice"); }
}

[EditorExtension]
public sealed class ExtendedInspector : ComponentInspector<ExtendedThing>
{
    public override bool Draw(IEditor editor, IEditorControls ui, int entity, ref ExtendedThing value) { value.Size *= 2; return value.Size > 1; }
}

// (after the first in the order of names: the component has one)
[EditorExtension]
public sealed class ExtendedInspectorToo : ComponentInspector<ExtendedThing>
{
    public override bool Draw(IEditor editor, IEditorControls ui, int entity, ref ExtendedThing value) => false;
}

[EditorExtension]
public sealed class ExtendedDrawer : FieldDrawer<ExtendedMarkAttribute>
{
    public override bool Draw(IEditorControls ui, string label, System.Reflection.FieldInfo field, ref object value) => false;
}

[EditorExtension]
public sealed class ExtendedGizmo : ViewGizmo<ExtendedThing>
{
    public override void Draw(IEditor editor, DebugShapes shapes, int entity, in ExtendedThing value, bool selected) { }
}

[EditorExtension]
public sealed class BrokenPanel : EditorPanel
{
    public BrokenPanel() => throw new InvalidOperationException("cannot be made");
    public override void Draw(IEditor editor, IEditorControls ui) { }
}

[EditorExtension] public sealed class NoExtension { }

public static class ExtendedCommands
{
    public static int Ran;
    [EditorCommand("Run it")] public static void Run() => Ran++;
    [EditorCommand("Wrong")] public static int Wrong(int number) => number;
}

/// <summary>Extensions of the editor: they are found by their attributes, and a broken one is reported and left alone.</summary>
static class ExtensionTests
{
    static ExtensionCatalog Catalog() => new(typeof(ExtensionTests).Assembly);

    [Test]
    public static void ExtensionsAreFound()
    {
        var found = Catalog();
        Check.That(found.Panels.Count == 1 && found.Panels[0] is { Name: "Counter", Help: "counts" }, "the panel, by the name it gives itself");
        Check.That(found.InspectorOf(typeof(ExtendedThing))?.Extension is ExtendedInspector && found.Inspectors.Count == 1, "one inspector for a component");
        Check.That(found.DrawerOf(typeof(ExtendedThing).GetField("Marked"))?.Extension is ExtendedDrawer && found.DrawerOf(typeof(ExtendedThing).GetField("Size")) == null, "a drawer for the marked field alone");
        Check.That(found.Gizmos.Count == 1 && found.Commands.Count == 1, "a gizmo and a command");
        int before = ExtendedCommands.Ran;
        found.Commands[0].Run(null);
        Check.That(ExtendedCommands.Ran == before + 1, "the command runs");
    }

    [Test]
    public static void BrokenOnesAreReported()
    {
        var problems = Catalog().Problems;
        Check.That(problems.Any(p => p.Contains(nameof(BrokenPanel)) && p.Contains("cannot be made")), "one that throws when it is made");
        Check.That(problems.Any(p => p.Contains(nameof(NoExtension))), "a class that is no extension");
        Check.That(problems.Any(p => p.Contains("ExtendedCommands.Wrong")), "a method that is no command");
        Check.That(problems.Any(p => p.Contains(nameof(ExtendedInspectorToo))), "a second inspector for a component");
        var missing = new ExtensionCatalog(["/no/such.dll"], _ => throw new InvalidOperationException("not asked for"));
        Check.That(!missing.Any && missing.Problems.Count == 1, "an assembly that is not built");
        var unreadable = new ExtensionCatalog([typeof(ExtensionTests).Assembly.Location], _ => throw new BadImageFormatException("bad"));
        Check.That(!unreadable.Any && unreadable.Problems.Count == 1, "an assembly that cannot be read");
    }

    [Test]
    public static void AFaultStopsOneExtension()
    {
        var entry = Catalog().Panels[0];
        var panel = (CounterPanel)entry.Extension;
        int told = 0;
        void Draw() => panel.Draw(null, null);
        Check.That(entry.Call(Draw, _ => told++) && entry.Fault == null, "it is drawn");
        Check.That(!entry.Call(Draw, _ => told++) && entry.Fault != null && told == 1, "it throws, and that is told");
        Check.That(!entry.Call(Draw, _ => told++) && panel.Calls == 2 && told == 1, "after that it is not called, and nothing is told again");
        entry.TryAgain();
        Check.That(entry.Call(Draw, _ => told++) && panel.Calls == 3, "until it is tried again");
    }
}
