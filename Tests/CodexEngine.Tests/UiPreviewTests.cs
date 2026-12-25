using CodexEngine.Ui;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Tests;

/// <summary>The UI preview's command line, and the parts of the UI that need no window.</summary>
static class UiPreviewTests
{
    sealed class Demo : UiDemo
    {
        public override IReadOnlyList<string> Names => ["shop", "map"];
        public override void Begin(UiHost host, UiScreen screen, string name, GraphicsDevice device) { }
        public override void Frame(int frame, double seconds) { }
    }

    static UiPreview.Options Parse(params string[] args) => UiPreview.Parse(args, new UiOptions(), new Demo());

    [Test]
    public static void TheCommandLineIsRead()
    {
        var none = Parse();
        Check.That(none is { Screen: null, Width: 1920, Height: 1080, Demo: null, DemoHook: null, Capture: null, CaptureAt: 30, Frames: 0, Modal: false, Alloc: false, Markers: false, Watch: false, Input: null, BackgroundPicture: null } && none.Sets.Count == 0, "nothing said");
        var all = Parse("--ui", "Shop", "--size", "1280x720", "--project", "Ui/Game.gumx", "--demo", "map", "--lang", "de", "--capture", "a.png", "--capture-at", "5", "--frames", "9", "--input", "3:key:Tab", "--modal", "--alloc", "--markers", "--watch",
            "--set", "Title.Text=a=b", "--background", "1,2,3", "--set", "Bar.Panel.Width=5");
        Check.That(all is { Screen: "Shop", Width: 1280, Height: 720, Demo: "map", DemoHook: Demo, Language: "de", Capture: "a.png", CaptureAt: 5, Frames: 9, Input: "3:key:Tab", Modal: true, Alloc: true, Markers: true, Watch: true }, "all of it");
        Check.That(all.Ui.Project == Path.GetFullPath("Ui/Game.gumx") && all.Background == new Color(1, 2, 3), "its project and colour");
        Check.That(all.Sets.SequenceEqual([("Title.Text", "a=b"), ("Bar.Panel.Width", "5")]), "each value, up to the first =");
        Check.That(Parse("--ui", "none", "--background", "sky.png") is { Screen: null } picture && picture.BackgroundPicture == Path.GetFullPath("sky.png") && picture.Background == new Color(40, 60, 80), "a picture behind no screen");
        Check.That(Parse("--ui").Screen == null, "a name that is missing");
        foreach (string wrong in new[] { "Title", "=5" })
            try { Parse("--set", wrong); throw new TestFailure(wrong); } catch (ArgumentException e) { Check.That(e.Message.Contains(wrong), "what was wrong"); }
    }

    [Test]
    public static void WhatItCannotShowItSays()
    {
        Check.That(UiPreview.Run(Parse("--lang", "de")) == 1 && UiPreview.Run(Parse("--demo", "castle")) == 1 && UiPreview.Run(UiPreview.Parse(["--demo", "map"], new UiOptions())) == 1, "before a window is opened");
    }

    /// <summary>A key that was held while the UI was deaf is not a key pressed when it hears again.</summary>
    [Test]
    public static void DeafKeysHearNothingOfBefore()
    {
        var keys = new UiHost.DeafKeys { Synthetic = new KeyboardState(Keys.A) };
        keys.Update(); Check.That(keys.IsKeyDown(Keys.A) && keys.KeyPushed(Keys.A) && !keys.IsKeyDown(Keys.B), "pressed");
        keys.Update(); Check.That(keys.IsKeyDown(Keys.A) && !keys.KeyPushed(Keys.A), "held");
        keys.Deaf = true; keys.Update(); Check.That(!keys.IsKeyDown(Keys.A), "deaf"); keys.Update();
        keys.Synthetic = new KeyboardState(Keys.A, Keys.Enter);
        keys.Deaf = false; keys.Update();
        Check.That(!keys.IsKeyDown(Keys.Enter) && !keys.KeyPushed(Keys.Enter) && !keys.IsKeyDown(Keys.A), "what is still held says nothing");
        keys.Synthetic = new KeyboardState(Keys.A, Keys.B); keys.Update();
        Check.That(keys.KeyPushed(Keys.B) && !keys.KeyReleased(Keys.Enter) && !keys.IsKeyDown(Keys.A), "nor does its release; a new key does");
        keys.Update(); keys.Synthetic = new KeyboardState(Keys.Enter); keys.Update();
        Check.That(keys.KeyPushed(Keys.Enter) && keys.KeyReleased(Keys.B) && !keys.KeyReleased(Keys.A), "pressed anew it is heard");
    }

    [Test]
    public static void PlacesHoldTheirPoints()
    {
        var place = new UiPlace(10, 20, 30, 40, true, false);
        Check.That(place.Holds(10, 20) && place.Holds(39.9f, 59.9f) && !place.Holds(40, 30) && !place.Holds(20, 60) && !place.Holds(9.9f, 30), "from its corner up to the other");
        var region = new UiRegion(new Rectangle(1, 2, 3, 4), true);
        Check.That(region.Visible && region.Pixels == new Rectangle(1, 2, 3, 4), "as given");
    }
}
