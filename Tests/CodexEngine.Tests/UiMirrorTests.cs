using CodexEngine.Ui;
using Gum.Converters;
using Gum.DataTypes;
using Gum.GueDeriving;
using Gum.Managers;
using Gum.Wireframe;
using RenderingLibrary.Graphics;

namespace CodexEngine.Tests;

/// <summary>A layout for languages from right to left, laid out by Gum with no window.</summary>
static class UiMirrorTests
{
    static ContainerRuntime Box(string name, float x, float width, GeneralUnitType units = GeneralUnitType.PixelsFromSmall, HorizontalAlignment origin = HorizontalAlignment.Left) =>
        new() { Name = name, X = x, Width = width, Height = 10, WidthUnits = DimensionUnitType.Absolute, HeightUnits = DimensionUnitType.Absolute, XUnits = units, XOrigin = origin };

    static ContainerRuntime Root(params GraphicalUiElement[] children)
    {
        var root = Box("Root", 0, 200);
        foreach (var child in children) root.Children.Add(child);
        return root;
    }

    /// <summary>Whatever a child is placed from, it ends as far from the right as it was from the left.</summary>
    [Test]
    public static void EverySideIsTheOther()
    {
        GeneralUnitType[] units = [GeneralUnitType.PixelsFromSmall, GeneralUnitType.PixelsFromLarge, GeneralUnitType.PixelsFromMiddle, GeneralUnitType.Percentage];
        foreach (var unit in units)
            foreach (var origin in new[] { HorizontalAlignment.Left, HorizontalAlignment.Center, HorizontalAlignment.Right })
            {
                var child = Box("Child", 12, 30, unit, origin);
                var inner = Box("Inner", 3, 5); child.Children.Add(inner);
                var root = Root(child);
                root.UpdateLayout();
                float left = child.AbsoluteLeft, innerLeft = inner.AbsoluteLeft;
                UiMirror.Apply(root); root.UpdateLayout();
                Check.Near(child.AbsoluteLeft, 200 - left - 30, .01f, $"{unit} from {origin}");
                Check.Near(inner.AbsoluteLeft, 200 - innerLeft - 5, .01f, "what is in it");
                UiMirror.Apply(root); root.UpdateLayout();
                Check.Near(child.AbsoluteLeft, left, .01f, "and back");
            }
    }

    [Test]
    public static void ARowRunsTheOtherWay()
    {
        GraphicalUiElement a = Box("A", 0, 20), b = Box("B", 0, 30), c = Box("C", 0, 40);
        var row = Box("Row", 0, 0); row.WidthUnits = DimensionUnitType.RelativeToChildren; row.ChildrenLayout = ChildrenLayout.LeftToRightStack;
        foreach (var x in new[] { a, b, c }) row.Children.Add(x);
        var root = Root(row);
        UiMirror.Apply(root); root.UpdateLayout();
        Check.That(row.Children.Select(x => x.Name).SequenceEqual(["C", "B", "A"]), "its order");
        Check.That(a.AbsoluteLeft == 180 && b.AbsoluteLeft == 150 && c.AbsoluteLeft == 110, $"from the right: {a.AbsoluteLeft}, {b.AbsoluteLeft}, {c.AbsoluteLeft}");
    }
}
