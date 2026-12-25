using System.Collections;
using System.ComponentModel;
using System.ComponentModel.Design.Serialization;
using System.Globalization;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>The type converters an editor finds on the mathematical types.</summary>
static class FrameworkDesignTests
{
    static readonly (object Value, string Text)[] values =
    [
        (new Vector2(1.5f, -2), "1.5, -2"), (new Vector3(1.5f, -2, 3), "1.5, -2, 3"), (new Vector4(1, 2, 3, 4.25f), "1, 2, 3, 4.25"), (new Quaternion(0, .5f, 1, 2), "0, 0.5, 1, 2"),
        (new Point(3, -4), "3, -4"), (new Color(1, 2, 3, 4), "1, 2, 3, 4"),
        (new Rectangle(1, 2, 3, 4), null), (new Matrix(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16), null), (new Plane(1, 2, 3, 4), null),
        (new Ray(Vector3.One, Vector3.Up), null), (new BoundingBox(Vector3.Zero, Vector3.One), null), (new BoundingSphere(Vector3.One, 2), null),
    ];

    [Test]
    public static void TheConvertersAreFoundOnTheirTypes()
    {
        foreach (var (value, _) in values)
            Check.That(TypeDescriptor.GetConverter(value.GetType()).GetType().Name == value.GetType().Name + "Converter", $"{value.GetType().Name} has its own");
    }

    [Test]
    public static void TextGoesBothWays()
    {
        foreach (var (value, text) in values)
        {
            var converter = TypeDescriptor.GetConverter(value.GetType());
            Check.That(converter.CanConvertFrom(typeof(string)) == (text != null), $"{value.GetType().Name} from text");
            if (text == null) continue;
            Check.That((string)converter.ConvertTo(null, CultureInfo.InvariantCulture, value, typeof(string)) == text, $"{value} is written {converter.ConvertTo(null, CultureInfo.InvariantCulture, value, typeof(string))}");
            Check.That(converter.ConvertFrom(null, CultureInfo.InvariantCulture, " " + text + " ").Equals(value), $"{text} is read");
            // Where a comma is the decimal point, another character is between the numbers.
            var german = CultureInfo.GetCultureInfo("de-DE");
            var written = (string)converter.ConvertTo(null, german, value, typeof(string));
            Check.That(converter.ConvertFrom(null, german, written).Equals(value), $"{written} in German");
        }
    }

    [Test]
    public static void AValueIsTakenApartAndMadeAgain()
    {
        foreach (var (value, _) in values)
        {
            var converter = TypeDescriptor.GetConverter(value.GetType());
            Check.That(converter.GetPropertiesSupported() && converter.GetCreateInstanceSupported(), "supported");
            var parts = new Hashtable();
            foreach (PropertyDescriptor property in converter.GetProperties(value))
            {
                Check.That(property.ComponentType == value.GetType() && !property.IsReadOnly && !property.CanResetValue(value) && property.ShouldSerializeValue(value) && property.Equals(property) && property.PropertyType != null, "a part");
                parts[property.Name] = property.GetValue(value);
                // Set into another one of the kind.
                object other = Activator.CreateInstance(value.GetType());
                property.SetValue(other, parts[property.Name]);
                Check.That(property.GetValue(other).Equals(parts[property.Name]), $"{value.GetType().Name}.{property.Name} is set");
            }
            var again = converter.CreateInstance(parts);
            Check.That(again.Equals(value), $"{value} from its parts is {again}");
            bool refused = false;
            try { converter.CreateInstance(null); } catch (ArgumentNullException) { refused = true; }
            Check.That(refused, "no parts, nothing made");
        }
    }

    [Test]
    public static void ACallThatMakesTheValueIsWritten()
    {
        foreach (var (value, _) in values)
        {
            var converter = TypeDescriptor.GetConverter(value.GetType());
            Check.That(converter.CanConvertTo(typeof(InstanceDescriptor)), "it can");
            var made = (InstanceDescriptor)converter.ConvertTo(null, CultureInfo.InvariantCulture, value, typeof(InstanceDescriptor));
            Check.That(made.Invoke().Equals(value), $"{value} by its constructor");
        }
    }
}
