using CodexEngine.Accessibility;
using CodexEngine.Localization;
using Gum.DataTypes;
using Gum.GueDeriving;
using Gum.Managers;
using Gum.Wireframe;
using RenderingLibrary.Graphics;

namespace CodexEngine.Ui;

/// <summary>
/// The lines of a <see cref="SubtitleBoard"/> at the foot of the screen, built in code: a plain presenter for a game without one of its own.
/// Size, ground and names follow the <see cref="AccessibilitySettings"/>; contrast makes the letters yellow on solid black.
/// Call <see cref="Update"/> once a frame.
/// </summary>
public sealed class UiSubtitles
{
    readonly SubtitleBoard board;
    readonly AccessibilitySettings settings;
    readonly TextTable table;
    readonly ContainerRuntime stack;
    readonly List<(ContainerRuntime Row, ColoredRectangleRuntime Ground, TextRuntime Text)> rows = new();
    int lines = -1, asked = -1, language = -1;

    /// <param name="table">Turns the lines' keys into text; null: they are the text.</param>
    /// <param name="font">A family of the Gum project or of <see cref="UiFonts"/>; null: Gum's default.</param>
    /// <param name="bottom">Canvas units kept free under them.</param>
    public UiSubtitles(SubtitleBoard board, AccessibilitySettings settings, TextTable table = null, string font = null, int fontSize = 28, float bottom = 80, float widest = 1100)
    {
        this.board = board; this.settings = settings; this.table = table;
        stack = new ContainerRuntime
        {
            Name = "Subtitles", ChildrenLayout = ChildrenLayout.TopToBottomStack, StackSpacing = 4, WidthUnits = DimensionUnitType.RelativeToParent, Width = 0,
            HeightUnits = DimensionUnitType.RelativeToChildren, Height = 0, YUnits = Gum.Converters.GeneralUnitType.PixelsFromLarge, YOrigin = VerticalAlignment.Bottom, Y = -bottom,
        };
        for (int i = 0; i < 8; i++)
        {
            var row = new ContainerRuntime
            {
                XUnits = Gum.Converters.GeneralUnitType.PixelsFromMiddle, XOrigin = HorizontalAlignment.Center, WidthUnits = DimensionUnitType.RelativeToChildren, Width = 24,
                HeightUnits = DimensionUnitType.RelativeToChildren, Height = 8, Visible = false,
            };
            var ground = new ColoredRectangleRuntime { WidthUnits = DimensionUnitType.RelativeToParent, Width = 0, HeightUnits = DimensionUnitType.RelativeToParent, Height = 0, Red = 0, Green = 0, Blue = 0 };
            var text = new TextRuntime
            {
                XUnits = Gum.Converters.GeneralUnitType.PixelsFromMiddle, XOrigin = HorizontalAlignment.Center, YUnits = Gum.Converters.GeneralUnitType.PixelsFromMiddle, YOrigin = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, WidthUnits = DimensionUnitType.RelativeToChildren, Width = 0, MaxWidth = widest, HeightUnits = DimensionUnitType.RelativeToChildren, Height = 0, FontSize = fontSize,
            };
            if (font != null) text.Font = font;
            row.Children.Add(ground); row.Children.Add(text);
            stack.Children.Add(row);
            rows.Add((row, ground, text));
        }
        stack.AddToRoot();
    }

    public bool Visible { get => stack.Visible; set => stack.Visible = value; }

    public void Update()
    {
        int spoken = table?.Revision ?? 0;
        if (lines == board.Revision && asked == settings.Revision && language == spoken) return;
        (lines, asked, language) = (board.Revision, settings.Revision, spoken);
        var shown = board.Lines;
        for (int i = 0; i < rows.Count; i++)
        {
            var (row, ground, text) = rows[i];
            row.Visible = i < shown.Length;
            if (i >= shown.Length) continue;
            ref readonly var line = ref shown[i];
            string words = Words(line.Text);
            if (line.Caption) words = "[" + words + "]";
            else if (settings.SpeakerNames && !line.Speaker.IsEmpty) words = Words(line.Speaker) + ": " + words;
            text.Text = words;
            text.FontScale = settings.SubtitleSize;
            (text.Red, text.Green, text.Blue) = (255, 255, settings.HighContrast ? 0 : 255);
            ground.Alpha = settings.HighContrast ? 255 : (int)(settings.SubtitleBackground * 255);
        }
    }

    string Words(CodexEngine.Runtime.Entities.Symbol key) => table != null ? table.Get(key.ToString()) : key.ToString();
}
