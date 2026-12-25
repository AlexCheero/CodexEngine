using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics.PackedVector;

namespace CodexEngine.Tests;

/// <summary>Color: its bytes, blends and names.</summary>
static class FrameworkColorTests
{
    [Test]
    public static void ByteLayoutAndChannels()
    {
        var c = new Color(1, 2, 3, 4);
        Check.That(c.PackedValue == 0x04030201 && c.R == 1 && c.G == 2 && c.B == 3 && c.A == 4, "red lowest, alpha highest");
        c.R = 10; c.G = 20; c.B = 30; c.A = 40;
        Check.That(c.PackedValue == 0x281E140A, "channels are set apart");
        c.PackedValue = 0xFF00FF00;
        Check.That(c == new Color(0, 255, 0), "opaque unless told");
        Check.That(new Color(300, -5, 256, 999) == new Color(255, 0, 255, 255) && new Color(-1, 999, 3) == new Color(0, 255, 3, 255), "whole numbers are clamped");
        Check.That(new Color(2f, -1f, .5f) == new Color(255, 0, 128) && new Color(1f, 0f, 0f, -3f) == new Color(255, 0, 0, 0), "fractions are clamped and rounded");
        Check.That(System.Runtime.InteropServices.Marshal.SizeOf<Color>() == 4, "four bytes");
        Check.That(new Color(1, 2, 3).ToString() == "{R:1 G:2 B:3 A:255}", "as text");
    }

    [Test]
    public static void EveryByteSurvivesTheTripThroughFloats()
    {
        for (int i = 0; i < 256; i++)
        {
            var c = new Color(i, 255 - i, i / 2, i ^ 0x55);
            Check.That(new Color(c.ToVector4()) == c, "through a Vector4");
            Check.That(new Color(c.ToVector3()) == new Color(c.R, c.G, c.B), "through a Vector3");
            var v = c.ToVector4();
            Check.That(new Color(v.X, v.Y, v.Z, v.W) == c && new Color(v.X, v.Y, v.Z).G == c.G, "through four floats");
            IPackedVector packed = new Color();
            packed.PackFromVector4(v);
            Check.That(((Color)packed) == c && packed.ToVector4() == v && ((IPackedVector<uint>)packed).PackedValue == c.PackedValue, "as a packed vector");
        }
    }

    [Test]
    public static void BlendsScalesAndPremultiplies()
    {
        Color a = new(0, 100, 200, 255), b = new(100, 200, 0, 55);
        Check.That(Color.Lerp(a, b, 0) == a && Color.Lerp(a, b, 1) == b && Color.Lerp(a, b, .5f) == new Color(50, 150, 100, 155), "lerp");
        Check.That(Color.Lerp(a, b, -3) == a && Color.Lerp(a, b, 9) == b, "never past its ends");
        Check.That(a * .5f == new Color(0, 50, 100, 127) && Color.Multiply(a, 2) == new Color(0, 200, 255, 255), "scaled, clamped");
        Check.That(Color.FromNonPremultiplied(200, 100, 50, 128) == new Color(200 * 128 / 255, 100 * 128 / 255, 50 * 128 / 255, 128), "premultiplied bytes");
        Check.That(Color.FromNonPremultiplied(new Vector4(1, .5f, 0, .5f)) == new Color(.5f, .25f, 0, .5f), "premultiplied floats");
        Check.That(Color.FromNonPremultiplied(9, 9, 9, 0) == new Color(0, 0, 0, 0), "nothing of what is not seen");
        for (int i = 0; i <= 255; i++) Check.That(Color.FromNonPremultiplied(i, i, i, 255) == new Color(i, i, i), "an opaque one stays");
    }

    [Test]
    public static void EqualityAndHash()
    {
        Color a = new(1, 2, 3), b = new(1, 2, 3), c = new(1, 2, 3, 4);
        Check.That(a == b && a.Equals(b) && a.Equals((object)b) && a.GetHashCode() == b.GetHashCode() && !(a != b), "equal");
        Check.That(a != c && !a.Equals(c) && !a.Equals("a") && !a.Equals(null), "not equal");
    }

    [Test]
    public static void NamedColoursAreTheWebs()
    {
        int named = 0;
        foreach (var property in typeof(Color).GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.PropertyType == typeof(Color)))
        {
            var c = (Color)property.GetValue(null);
            named++;
            // (XNA's is of premultiplied alpha: nothing at all, where the web's is white)
            if (property.Name == "Transparent") { Check.That(c.PackedValue == 0, "transparent is nothing"); continue; }
            // (and this one is of .NET's own first table, which had a slip in its blue)
            if (property.Name == "DarkSeaGreen") { Check.That(c == new Color(143, 188, 139), "XNA's dark sea green"); continue; }
            var web = System.Drawing.Color.FromName(property.Name);
            Check.That(web.IsKnownColor, $"{property.Name} is a colour of the web");
            Check.That(c == new Color(web.R, web.G, web.B, web.A), $"{property.Name} is {c}, not {web}");
        }
        Check.That(named > 135, $"{named} names");
    }
}
