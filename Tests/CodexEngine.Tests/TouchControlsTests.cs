using CodexEngine.Devices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Input.Touch;

namespace CodexEngine.Tests;

/// <summary>Sticks, drag zones and buttons of a touch screen, the fingers given.</summary>
static class TouchControlsTests
{
    const float Wide = 2000, High = 1000;
    static TouchLocation Down(int id, float x, float y) => new(id, TouchLocationState.Pressed, new(x, y));
    static TouchLocation Moved(int id, float x, float y) => new(id, TouchLocationState.Moved, new(x, y));

    [Test]
    public static void FingersWorkAtOnce()
    {
        var touch = new TouchControls { StickReach = .1f, DeadZone = .1f };
        int walk = touch.AddStick(0, 0, .5f, 1), look = touch.AddDrag(.5f, 0, 1, 1), fire = touch.AddButton(new(1, 1), new(-.2f, -.2f), .1f, look);
        touch.Update(Wide, High, [Down(1, 300, 600), Down(2, 1800, 800)], default);
        Check.That(touch.Held(walk) && touch.Stick(walk) == Vector2.Zero, "the stick is where the finger came down");
        Check.That(touch.Pressed(fire) && touch.Held(fire) && !touch.Held(look), "a button lies over the zone");
        touch.Update(Wide, High, [Moved(1, 300, 500), Moved(2, 1850, 780)], default);
        Check.That(Vector2.Distance(touch.Stick(walk), new(0, 1)) < 1e-4f, "up the screen is ahead, and the reach is the whole value");
        Check.That(!touch.Pressed(fire) && touch.Held(fire), "pressed for one frame");
        Check.That(Vector2.Distance(touch.Drag(look), new(.05f, -.02f)) < 1e-4f, "the finger that fires aims as well");
        touch.Update(Wide, High, [Moved(1, 300, 500)], default);
        Check.That(touch.Released(fire) && !touch.Held(fire) && touch.Drag(look) == Vector2.Zero && touch.Held(walk), "a lifted finger lets go of its own only");
    }

    [Test]
    public static void WhatIsOffTakesNothing()
    {
        var touch = new TouchControls();
        int button = touch.AddButton(new(.5f, .5f), default, .1f);
        touch.Switch(button, false);
        touch.Update(Wide, High, [Down(1, 1000, 500)], default);
        Check.That(!touch.Held(button), "off");
        touch.Switch(button, true);
        touch.Update(Wide, High, [Moved(1, 1000, 500)], default);
        Check.That(!touch.Held(button), "a finger that was there before takes nothing new");
    }

    [Test]
    public static void TheMouseCanBeAFinger()
    {
        var touch = new TouchControls { MouseIsFinger = true };
        int button = touch.AddButton(new(.5f, .5f), default, .1f);
        var pressed = new MouseState(1000, 500, 0, ButtonState.Pressed, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
        touch.Update(Wide, High, [], pressed);
        Check.That(touch.Pressed(button) && touch.Used, "pressed by the mouse");
        touch.Update(Wide, High, [], default);
        Check.That(touch.Released(button), "and released");
    }
}
