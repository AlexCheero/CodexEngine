using Gum.Converters;
using Gum.Forms.Controls;
using Gum.Managers;
using Gum.Wireframe;
using Gum.GueDeriving;
using RenderingLibrary.Graphics;

namespace CodexEngine.Ui;

/// <summary>
/// Turns a built screen round for languages read from right to left: what was placed from the left is placed from the right,
/// texts aligned left are aligned right. Set <see cref="UiHost.Mirrored"/> to have it done to every screen.
/// <para>What Gum has no mirrored kind of stays: a row of children keeps filling from the left, with the children in turned
/// order where the row is as wide as they are; a grid keeps its order. Positions the game sets itself afterwards are its own to turn.</para>
/// </summary>
public static class UiMirror
{
    public static void Apply(GraphicalUiElement element)
    {
        if (element is InteractiveGue { FormsControlAsObject: TextBoxBase }) return;
        if (element is TextRuntime text)
            text.HorizontalAlignment = text.HorizontalAlignment switch { HorizontalAlignment.Left => HorizontalAlignment.Right, HorizontalAlignment.Right => HorizontalAlignment.Left, var middle => middle };
        if (element.Children == null) return;
        bool row = element.ChildrenLayout == ChildrenLayout.LeftToRightStack;
        // (a forms control finds its parts by name, not by place)
        if (row && element.WidthUnits == Gum.DataTypes.DimensionUnitType.RelativeToChildren)
            for (int i = 1; i < element.Children.Count; i++) element.Children.Move(i, 0);
        bool placed = element.ChildrenLayout is ChildrenLayout.Regular or ChildrenLayout.TopToBottomStack;
        for (int i = 0; i < element.Children.Count; i++)
        {
            if (element.Children[i] is not GraphicalUiElement child) continue;
            if (placed) Turn(child);
            Apply(child);
        }
    }

    /// <summary>One element, within its parent.</summary>
    static void Turn(GraphicalUiElement element)
    {
        float x = element.X;
        switch (element.XUnits)
        {
            case GeneralUnitType.PixelsFromSmall: element.XUnits = GeneralUnitType.PixelsFromLarge; element.X = -x; break;
            case GeneralUnitType.PixelsFromLarge: element.XUnits = GeneralUnitType.PixelsFromSmall; element.X = -x; break;
            case GeneralUnitType.PixelsFromMiddle: element.X = -x; break;
            case GeneralUnitType.Percentage: element.X = 100 - x; break;
            default: return;
        }
        element.XOrigin = element.XOrigin switch { HorizontalAlignment.Left => HorizontalAlignment.Right, HorizontalAlignment.Right => HorizontalAlignment.Left, var middle => middle };
    }
}
