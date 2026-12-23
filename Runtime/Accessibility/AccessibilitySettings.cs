using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Numerics;

namespace CodexEngine.Accessibility;

/// <summary>Kinds of colour vision a picture can be adapted to: without the red, green or blue cones.</summary>
public enum ColorVision : byte { Normal, Protanopia, Deuteranopia, Tritanopia }

/// <summary>
/// What a player asks for to be able to play: a service of the world, saved as a file of its own. Setting something changes
/// nothing by itself: the interface, the subtitles and the filter of the picture read it, and the game reads the rest where it
/// shakes its camera or flashes. After writing to it call <see cref="Touch"/>.
/// </summary>
public sealed class AccessibilitySettings
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>How much larger the interface is drawn: 0.5 to 3.</summary>
    public float TextScale = 1;
    public bool Subtitles = true;
    /// <summary>Sounds told in words too: a door, a siren.</summary>
    public bool Captions;
    public bool SpeakerNames = true;
    /// <summary>Of a line, on top of <see cref="TextScale"/>: 0.5 to 3; and how solid the ground behind it is: 0 to 1.</summary>
    public float SubtitleSize = 1, SubtitleBackground = .6f;
    public bool HighContrast;
    public ColorVision ColorVision;
    /// <summary>How far the colours are shifted: 0 to 1.</summary>
    public float ColorStrength = 1;
    /// <summary>Fewer sweeping movements: a cut for a blend, no bobbing of the view. The game's to follow.</summary>
    public bool ReduceMotion;
    /// <summary>What to multiply camera shake with, and the brightness of flashes: 0 to 1.</summary>
    public float CameraShake = 1, Flashes = 1;
    /// <summary>Actions that a press turns on and another off, which otherwise last as long as the button is held.</summary>
    public HashSet<string> Toggled = new(StringComparer.Ordinal);
    /// <summary>The focused control is told as text (<c>UiHost.Narrated</c>), for a voice.</summary>
    public bool Narration;
    /// <summary>What a newer version of the game wrote.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement> Unknown { get; set; }

    /// <summary>Changes with each <see cref="Touch"/>, for those that keep something made from the settings.</summary>
    [JsonIgnore] public int Revision { get; private set; }
    public event Action Changed;

    /// <summary>Brings the numbers into their ranges and tells who listens.</summary>
    public void Touch()
    {
        TextScale = In(TextScale, .5f, 3, 1); SubtitleSize = In(SubtitleSize, .5f, 3, 1); SubtitleBackground = In(SubtitleBackground, 0, 1, .6f);
        ColorStrength = In(ColorStrength, 0, 1, 1); CameraShake = In(CameraShake, 0, 1, 1); Flashes = In(Flashes, 0, 1, 1);
        if (!Enum.IsDefined(ColorVision)) ColorVision = ColorVision.Normal;
        Toggled = Toggled == null ? new(StringComparer.Ordinal) : Toggled.Comparer == StringComparer.Ordinal ? Toggled : new(Toggled, StringComparer.Ordinal);
        Revision++;
        Changed?.Invoke();
        static float In(float value, float least, float most, float usual) => float.IsFinite(value) ? Math.Clamp(value, least, most) : usual;
    }

    public string Write() => JsonSerializer.Serialize(this, Json);
    public static AccessibilitySettings Read(string json) { var settings = JsonSerializer.Deserialize<AccessibilitySettings>(json, Json) ?? new(); settings.Touch(); return settings; }

    /// <summary>The file's settings, or the usual ones when it is not there or cannot be read: a player is never kept out by it.</summary>
    public static AccessibilitySettings Load(string path)
    {
        try { return File.Exists(path) ? Read(File.ReadAllText(path)) : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        // (whole or not at all)
        File.WriteAllText(path + ".new", Write());
        File.Move(path + ".new", path, true);
    }
}

/// <summary>A button that is held, or pressed once for on and again for off.</summary>
public struct HoldOrToggle
{
    bool down, on;

    /// <summary>Whether the action goes on, from whether its button is down. Call it once a tick.</summary>
    public static bool Read(ref HoldOrToggle state, bool down, bool toggles)
    {
        if (!toggles) state.on = down;
        else if (down && !state.down) state.on = !state.on;
        state.down = down;
        return state.on;
    }
}

/// <summary>
/// Colours for eyes that miss a kind of cone: what such eyes cannot tell apart is found by simulating them (Machado, Oliveira
/// and Fernandes 2009) and moved into the colours they do see. One matrix on linear RGB; greys stay as they are.
/// </summary>
public static class ColorAdaptation
{
    // (rows: what red, green and blue become)
    static readonly Vector3[] Protan = [new(.152286f, 1.052583f, -.204868f), new(.114503f, .786281f, .099216f), new(-.003882f, -.048116f, 1.051998f)];
    static readonly Vector3[] Deutan = [new(.367322f, .860646f, -.227968f), new(.280085f, .672501f, .047413f), new(-.011820f, .042940f, .968881f)];
    static readonly Vector3[] Tritan = [new(1.255528f, -.076749f, -.178779f), new(-.078411f, .930809f, .147602f), new(.004733f, .691367f, .303900f)];

    static Vector3 Row(ColorVision vision, int row) => vision switch
    {
        ColorVision.Protanopia => Protan[row], ColorVision.Deuteranopia => Deutan[row], ColorVision.Tritanopia => Tritan[row],
        _ => new(row == 0 ? 1 : 0, row == 1 ? 1 : 0, row == 2 ? 1 : 0),
    };

    /// <summary>How the picture looks to such eyes, for whoever makes the game.</summary>
    public static void Simulate(ColorVision vision, out Vector3 red, out Vector3 green, out Vector3 blue) => (red, green, blue) = (Row(vision, 0), Row(vision, 1), Row(vision, 2));

    /// <summary>The matrix that adapts a picture, by its rows.</summary>
    public static void Adapt(ColorVision vision, float strength, out Vector3 red, out Vector3 green, out Vector3 blue)
    {
        var (lostRed, lostGreen, lostBlue) = (Vector3.UnitX - Row(vision, 0), Vector3.UnitY - Row(vision, 1), Vector3.UnitZ - Row(vision, 2));
        // What is lost in red goes to green and blue; what is lost in blue goes to red and green.
        bool blueCones = vision == ColorVision.Tritanopia;
        red = Vector3.UnitX + strength * (blueCones ? lostRed + .7f * lostBlue : Vector3.Zero);
        green = Vector3.UnitY + strength * (blueCones ? lostGreen + .7f * lostBlue : .7f * lostRed + lostGreen);
        blue = Vector3.UnitZ + strength * (blueCones ? Vector3.Zero : .7f * lostRed + lostBlue);
    }
}
