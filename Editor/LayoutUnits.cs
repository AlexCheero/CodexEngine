namespace CodexEngine.Editor;

/// <summary>
/// Gum's units as the numbers its files hold (PositionUnitType, DimensionUnitType, the alignments), and what a drag or a new
/// unit makes of a number. One axis at a time: a position is an offset of the thing's origin from a point of its parent.
/// </summary>
public static class LayoutUnits
{
    public static readonly (int Value, string Name)[] Across = [(0, "from the left"), (6, "from the middle"), (4, "from the right"), (2, "% of the parent's width")],
        Down = [(1, "from the top"), (7, "from the middle"), (5, "from the bottom"), (3, "% of the parent's height"), (8, "from the middle, up"), (9, "from the text's baseline")],
        Left = [(0, "its left edge"), (1, "its middle"), (2, "its right edge")], Top = [(0, "its top"), (1, "its middle"), (2, "its bottom"), (3, "its text's baseline")],
        Size = [(0, "pixels"), (2, "pixels more than the parent"), (1, "% of the parent"), (4, "pixels more than what is in it"), (7, "a share of what is left"), (5, "% of its other side"),
            (3, "% of its picture"), (6, "as its picture's shape"), (8, "pixels, with the font's scale"), (9, "pixels of the screen"), (10, "the larger of parent and contents")],
        Stack = [(0, "each where it says"), (1, "a column"), (2, "a row"), (3, "a grid, by rows"), (4, "a grid, by columns")],
        TextAcross = [(0, "left"), (1, "middle"), (2, "right")], TextDown = [(0, "top"), (1, "middle"), (2, "bottom")];

    /// <summary>The names of an enum's values, for the types a layout uses most; null for others.</summary>
    public static (int Value, string Name)[] Names(string variable, string type) => type switch
    {
        "PositionUnitType" => variable.StartsWith('X') || variable.Contains("X1") || variable.Contains("X2") ? Across : Down,
        "DimensionUnitType" => Size,
        "ChildrenLayout" => Stack,
        "HorizontalAlignment" => variable == "XOrigin" ? Left : TextAcross,
        "VerticalAlignment" => variable == "YOrigin" ? Top : TextDown,
        _ => null,
    };

    /// <summary>The share of the size its origin lies at.</summary>
    public static float Share(int origin) => origin switch { 1 => .5f, 2 => 1, _ => 0 };

    static bool Percent(int unit) => unit is 2 or 3;

    /// <summary>What a position's number changes by when the thing moves by so many canvas units.</summary>
    public static float Moved(int unit, float by, float parent) => Percent(unit) ? parent > 0 ? by / parent * 100 : 0 : unit == 8 ? -by : by;

    /// <summary>The number that leaves a thing where it is with a unit and an origin; NaN when that cannot be said.</summary>
    /// <param name="start">Its left edge (or top), from its parent's.</param>
    public static float Position(int unit, int origin, float start, float size, float parent)
    {
        float at = start + size * Share(origin);
        return unit switch
        {
            0 or 1 => at,
            6 or 7 => at - parent / 2,
            8 => parent / 2 - at,
            4 or 5 => at - parent,
            2 or 3 => parent > 0 ? at / parent * 100 : 0,
            _ => float.NaN,
        };
    }

    /// <summary>What a size's number changes by when the thing grows by so many canvas units; NaN: its size is not its own to say.</summary>
    public static float Grown(int unit, float by, float parent) => unit switch
    {
        0 or 2 or 4 or 8 or 10 => by,
        1 => parent > 0 ? by / parent * 100 : 0,
        _ => float.NaN,
    };

    /// <summary>The number that leaves a thing's size as it is with a unit; for units that do not count from the parent, a usual one.</summary>
    public static float SizeFor(int unit, float size, float parent) => unit switch
    {
        0 or 8 or 9 => size,
        2 => size - parent,
        1 => parent > 0 ? size / parent * 100 : 100,
        7 => 1,
        3 or 5 or 6 => 100,
        _ => 0,
    };
}
