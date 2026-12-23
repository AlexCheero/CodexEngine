using CodexECS;
using CodexEngine.Accessibility;
using CodexEngine.Runtime.Entities;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Tests;

/// <summary>A player's settings as a file, the subtitle board, and the matrices for colour vision.</summary>
static class AccessibilityTests
{
    [Test]
    public static void SettingsAreKept()
    {
        var settings = new AccessibilitySettings { TextScale = 9, ColorVision = ColorVision.Deuteranopia, CameraShake = float.NaN };
        settings.Toggled.Add("aim");
        settings.Touch();
        Check.That(settings.TextScale == 3 && settings.CameraShake == 1, "into their ranges");
        var json = settings.Write();
        Check.That(json.Contains("Deuteranopia"), "by name");
        var read = AccessibilitySettings.Read(json.Insert(json.IndexOf('{') + 1, "\"Later\": 5,"));
        Check.That(read.TextScale == 3 && read.ColorVision == ColorVision.Deuteranopia && read.Toggled.Contains("aim"), "as written");
        Check.That(read.Write().Contains("\"Later\""), "what it does not know stays");
        Check.That(AccessibilitySettings.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).Subtitles, "no file: the usual ones");
    }

    [Test]
    public static void ButtonsHoldOrToggle()
    {
        var state = default(HoldOrToggle);
        string Run(bool toggles, string downs) { state = default; return string.Concat(downs.Select(d => HoldOrToggle.Read(ref state, d == '1', toggles) ? '1' : '0')); }
        Check.That(Run(false, "0110") == "0110", "held");
        Check.That(Run(true, "0110011") == "0111100", "on, and off again");
    }

    [Test]
    public static void ColorsMoveAndGreysStay()
    {
        foreach (var vision in Enum.GetValues<ColorVision>())
        {
            ColorAdaptation.Adapt(vision, 1, out var red, out var green, out var blue);
            foreach (var row in new[] { red, green, blue }) Check.That(MathF.Abs(row.X + row.Y + row.Z - 1) < 1e-4f, $"{vision}: grey stays grey");
        }
        ColorAdaptation.Adapt(ColorVision.Normal, 1, out var r, out _, out _);
        Check.That(r == Vector3.UnitX, "nothing to do for most eyes");
        ColorAdaptation.Adapt(ColorVision.Protanopia, 1, out _, out var g, out _);
        Check.That(g.X > .3f, "red is given some green");
    }

    [Test]
    public static void SubtitlesComeAndGo()
    {
        var world = new EcsWorld();
        var board = new SubtitleBoard(2) { Step = .5f };
        var settings = new AccessibilitySettings();
        world.SetService(board); world.SetService(settings);
        var system = new SubtitleSystem(world);
        string Shown() { system.Tick(world); return string.Join(',', board.Lines.ToArray().Select(l => l.Text.ToString())); }
        Subtitles.Say(world, "a", length: 1); int long_ = Subtitles.Say(world, "b", length: 9);
        Check.That(Shown() == "a,b", "in order");
        int revision = board.Revision;
        Check.That(Shown() == "b" && board.Revision != revision, "one is over");
        Subtitles.Say(world, "c", length: 9); Subtitles.Say(world, "d", length: 9);
        Check.That(Shown() == "c,d" && Shown() == "c,d", "the oldest is pushed out and stays out");
        Subtitles.Say(world, "siren", length: 9, caption: true);
        Check.That(Shown() == "c,d", "captions only when asked for");
        settings.Subtitles = false; settings.Captions = true;
        Check.That(Shown() == "siren", "and without speech");
        world.Delete(long_);
        settings.Captions = false;
        Check.That(Shown() == "", "none");
    }
}
