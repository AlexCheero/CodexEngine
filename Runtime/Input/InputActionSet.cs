using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexEngine.InputActions;

/// <summary>What an action gives: a button is held or not, an axis is a number, a stick is two.</summary>
public enum InputKind : byte { Button, Axis, Stick }

/// <summary>What has to be done with a button's control: pressed, kept down for a time, let go of within one, or pressed twice within one.</summary>
public enum InputGesture : byte { Press, Hold, Tap, DoubleTap }

/// <summary>
/// One way to do an action: a control, or four (two for an axis) that make one of parts. Two bindings are equal when all of it is.
/// </summary>
public record struct InputBinding()
{
    public InputControl Control;
    /// <summary>The parts of a stick (W, S, A, D), or of an axis (<see cref="Right"/> is its plus, <see cref="Left"/> its minus).</summary>
    public InputControl Up, Down, Left, Right;
    /// <summary>What must be held with it.</summary>
    public InputControl With, WithToo;
    public InputGesture Gesture;
    /// <summary>The gesture's seconds: a hold's least, a tap's most, a double tap's most between the two presses. 0: the usual.</summary>
    public float Time;
    /// <summary>What counts as nothing in the middle, and what as everything from the edge on.</summary>
    public float DeadZone, MaxZone = 1;
    /// <summary>1 is even; above it a stick is finer near its middle.</summary>
    public float Curve = 1;
    public float Scale = 1, ScaleY = 1;
    public bool Invert, InvertY;
    /// <summary>It is a speed: times the frame's seconds. For a stick that turns what the mouse moves.</summary>
    public bool Rate;

    public readonly bool IsParts => Up != 0 || Down != 0 || Left != 0 || Right != 0;
    public readonly bool IsEmpty => Control == 0 && !IsParts;
    /// <summary>The device it is on: that of its control or first part.</summary>
    public readonly InputDevice Device => (Control != 0 ? Control : Up != 0 ? Up : Right != 0 ? Right : Left != 0 ? Left : Down).Device();
    public readonly bool Uses(InputControl control) => control != 0 && (Control == control || Up == control || Down == control || Left == control || Right == control);
    public static implicit operator InputBinding(InputControl control) => new() { Control = control };

    /// <summary>One of its controls.</summary>
    public readonly InputControl this[InputPart part] => part switch { InputPart.Up => Up, InputPart.Down => Down, InputPart.Left => Left, InputPart.Right => Right, _ => Control };
    public readonly InputBinding Put(InputPart part, InputControl control)
    {
        var b = this;
        switch (part)
        {
            case InputPart.Up: b.Up = control; break;
            case InputPart.Down: b.Down = control; break;
            case InputPart.Left: b.Left = control; break;
            case InputPart.Right: b.Right = control; break;
            default: b.Control = control; break;
        }
        return b;
    }
}

/// <summary>Which control of a binding is meant.</summary>
public enum InputPart : byte { Control, Up, Down, Left, Right }

/// <summary>One thing a player does, and the ways to do it: its default ones, and those of a player who changed them.</summary>
public sealed class InputAction
{
    public string Name { get; internal init; }
    public InputMap Map { get; internal init; }
    public InputKind Kind { get; internal init; }
    /// <summary>It has to be held to be of use, so a wheel's click cannot be bound to it.</summary>
    public bool Steady { get; internal init; }
    /// <summary>Its place among all actions of the set: what <see cref="InputPlayer"/> is asked with.</summary>
    public int Index { get; internal init; }
    /// <summary>"Map/Action", its name in an overrides file.</summary>
    public string Path => Map.Name + "/" + Name;
    internal InputBinding[] Defaults = [];
    internal InputBinding[] Now = [];
    public ReadOnlySpan<InputBinding> Bindings => Now;
    public ReadOnlySpan<InputBinding> DefaultBindings => Defaults;
}

/// <summary>Actions that make sense together and are switched on and off as one: on foot, driving, a menu.</summary>
public sealed class InputMap
{
    public string Name { get; internal init; }
    /// <summary>Whether a player starts with it on.</summary>
    public bool OnAtStart { get; internal init; }
    /// <summary>While it is on, maps with a lower <see cref="Order"/> give nothing: a menu over the game.</summary>
    public bool Covers { get; internal init; }
    public int Order { get; internal init; }
    public int Index { get; internal init; }
    internal readonly List<InputAction> Members = new();
    public IReadOnlyList<InputAction> Actions => Members;
}

/// <summary>
/// The actions of a game and what does them, from a JSON file (Docs/InputPhysicsAudio.md has its form), with one player's
/// changes on top. Two players with changes of their own have a set each.
/// </summary>
public sealed class InputActionSet
{
    readonly List<InputMap> maps = new();
    readonly List<InputAction> actions = new();
    internal List<InputMap> MapList => maps;
    public IReadOnlyList<InputMap> Maps => maps;
    public IReadOnlyList<InputAction> Actions => actions;
    /// <summary>Counts the changes of bindings.</summary>
    public int Revision { get; private set; }

    static readonly JsonDocumentOptions Loose = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static InputActionSet Load(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (Exception e) when (e is JsonException or FormatException) { throw new FormatException($"{path}: {e.Message}", e); }
    }

    public static InputActionSet Parse(string json)
    {
        var set = new InputActionSet();
        var root = JsonNode.Parse(json, documentOptions: Loose)?["maps"] as JsonObject ?? throw new FormatException("There are no \"maps\".");
        foreach (var (name, value) in root)
        {
            if (value is not JsonObject m) throw new FormatException($"{name}: a map is an object.");
            if (name.Contains('/')) throw new FormatException($"{name}: a name has no slash.");
            var map = new InputMap
            {
                Name = name, Index = set.maps.Count, OnAtStart = (bool?)m["on"] ?? true, Covers = (bool?)m["covers"] ?? false, Order = (int?)m["order"] ?? 0
            };
            set.maps.Add(map);
            if (m["actions"] is not JsonObject all) throw new FormatException($"{name}: there are no \"actions\".");
            foreach (var (action, a) in all)
            {
                string at = name + "/" + action;
                if (action.Contains('/')) throw new FormatException($"{at}: a name has no slash.");
                // (a list alone is a button's bindings)
                var list = a as JsonArray ?? a?["bindings"] as JsonArray;
                var kind = InputKind.Button;
                if (a is JsonObject && (string)a["kind"] is { } k && !Enum.TryParse(k, true, out kind)) throw new FormatException($"{at}: there is no kind {k}.");
                var made = new InputAction { Name = action, Map = map, Kind = kind, Index = set.actions.Count, Steady = a is JsonObject && ((bool?)a["steady"] ?? false) };
                if (list != null)
                {
                    made.Defaults = new InputBinding[list.Count];
                    for (int i = 0; i < list.Count; i++)
                    {
                        made.Defaults[i] = ReadBinding(list[i], at);
                        if (Fits(made, made.Defaults[i]) is { } wrong) throw new FormatException($"{at}: {wrong}");
                    }
                }
                made.Now = made.Defaults;
                set.actions.Add(made);
                map.Members.Add(made);
            }
        }
        return set;
    }

    /// <summary>What keeps a binding from being one of an action, or null.</summary>
    static string Fits(InputAction action, in InputBinding b)
    {
        if (b.IsEmpty) return null;
        if (b.Control != 0 && b.IsParts) return "a binding is a control or parts, not both";
        if (action.Kind != InputKind.Stick && (b.Control.IsStick() || b.Up != 0 || b.Down != 0)) return "only a Stick takes a control of two axes, or up and down";
        if (action.Kind == InputKind.Button && b.IsParts) return "a Button takes no parts";
        if (action.Steady && b.Control.IsPulse()) return "a wheel's click cannot be held";
        return null;
    }

    public InputAction Find(string path)
    {
        foreach (var a in actions)
            if (path.Length == a.Map.Name.Length + 1 + a.Name.Length && path.StartsWith(a.Map.Name, StringComparison.Ordinal) && path[a.Map.Name.Length] == '/' && path.EndsWith(a.Name, StringComparison.Ordinal)) return a;
        return null;
    }

    public InputMap FindMap(string name)
    {
        foreach (var m in maps) if (m.Name == name) return m;
        return null;
    }

    /// <summary>The number to ask a player with. Throws when the set has no such action, so a wrong name is seen at the start.</summary>
    public int Id(string path) => Find(path)?.Index ?? throw new KeyNotFoundException($"There is no input action {path}.");

    // ---------------------------------------------------------------- a player's changes

    /// <summary>Changes one binding, or adds one at the end. An empty one leaves the slot without a control. Throws when it does not fit the action.</summary>
    public void Bind(InputAction action, int slot, InputBinding binding)
    {
        if (Fits(action, in binding) is { } wrong) throw new ArgumentException($"{action.Path}: {wrong}.");
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, action.Now.Length);
        var now = new InputBinding[Math.Max(action.Now.Length, slot + 1)];
        action.Now.CopyTo(now, 0);
        now[slot] = binding;
        action.Now = Same(now, action.Defaults) ? action.Defaults : now;
        Revision++;
    }

    static bool Same(InputBinding[] a, InputBinding[] b) => a.AsSpan().SequenceEqual(b);

    public void Reset(InputAction action) { action.Now = action.Defaults; Revision++; }
    public void ResetAll() { foreach (var a in actions) a.Now = a.Defaults; Revision++; }

    /// <summary>Only what the player changed: by action, then by binding, as "Play/Jump": {"0": "F"}. Null is one taken away.</summary>
    public JsonObject SaveChanges()
    {
        var all = new JsonObject();
        foreach (var a in actions)
        {
            if (ReferenceEquals(a.Now, a.Defaults)) continue;
            var changes = new JsonObject();
            for (int i = 0; i < a.Now.Length; i++)
                if (i >= a.Defaults.Length || a.Now[i] != a.Defaults[i]) changes[i.ToString(CultureInfo.InvariantCulture)] = WriteBinding(in a.Now[i]);
            if (changes.Count > 0) all[a.Path] = changes;
        }
        return all;
    }

    /// <summary>
    /// Puts a player's changes on the defaults. What a newer version of the game no longer has, or reads otherwise, is
    /// left out and named in the list this returns.
    /// </summary>
    public List<string> LoadChanges(JsonObject from)
    {
        var left = new List<string>();
        ResetAll();
        foreach (var (path, value) in from)
        {
            if (Find(path) is not { } action || value is not JsonObject slots) { left.Add(path); continue; }
            foreach (var (key, b) in slots)
            {
                try
                {
                    if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int slot) || slot > action.Now.Length) { left.Add($"{path} {key}"); continue; }
                    Bind(action, slot, ReadBinding(b, path));
                }
                catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException) { left.Add($"{path} {key}: {e.Message}"); }
            }
        }
        return left;
    }

    /// <summary>Writes the player's changes to a file, whole or not at all.</summary>
    public void SaveChanges(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        string part = path + ".new";
        File.WriteAllText(part, SaveChanges().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(part, path, true);
    }

    /// <summary>Reads a player's changes when there are any. A file that cannot be read leaves the defaults and is named in the list.</summary>
    public List<string> LoadChanges(string path)
    {
        if (!File.Exists(path)) { ResetAll(); return []; }
        try { if (JsonNode.Parse(File.ReadAllText(path), documentOptions: Loose) is JsonObject o) return LoadChanges(o); }
        catch (Exception e) when (e is JsonException or IOException) { ResetAll(); return [e.Message]; }
        ResetAll();
        return ["It is not an object."];
    }

    // ---------------------------------------------------------------- one binding as JSON

    static InputControl Control(string name, string at) =>
        name.Length > 0 && !char.IsAsciiDigit(name[0]) && Enum.TryParse<InputControl>(name, true, out var c) ? c : throw new FormatException($"{at}: there is no control \"{name}\".");

    /// <summary>"Space", "LeftControl+S", or an object with the control or the parts and what is done with them.</summary>
    static InputBinding ReadBinding(JsonNode node, string at)
    {
        var b = new InputBinding();
        if (node == null) return b;
        if (node is JsonValue) return Combination(b, (string)node, at);
        if (node is not JsonObject o) throw new FormatException($"{at}: a binding is a name or an object.");
        foreach (var (key, value) in o)
            switch (key)
            {
                case "control": b = Combination(b, (string)value, at); break;
                case "up": b.Up = Control((string)value, at); break;
                case "down": b.Down = Control((string)value, at); break;
                case "left" or "minus": b.Left = Control((string)value, at); break;
                case "right" or "plus": b.Right = Control((string)value, at); break;
                case "gesture": if (!Enum.TryParse((string)value, true, out b.Gesture)) throw new FormatException($"{at}: there is no gesture {value}."); break;
                case "time": b.Time = (float)value; break;
                case "deadZone": b.DeadZone = (float)value; break;
                case "maxZone": b.MaxZone = (float)value; break;
                case "curve": b.Curve = (float)value; break;
                case "scale": b.Scale = b.ScaleY = (float)value; break;
                case "scaleY": b.ScaleY = (float)value; break;
                case "invert": b.Invert = (bool)value; break;
                case "invertY": b.InvertY = (bool)value; break;
                case "rate": b.Rate = (bool)value; break;
                default: throw new FormatException($"{at}: a binding has no \"{key}\".");
            }
        // (scale is of both unless scaleY says otherwise, whichever comes first)
        if (o["scaleY"] is { } y) b.ScaleY = (float)y;
        return b;
    }

    static InputBinding Combination(InputBinding b, string text, string at)
    {
        if (string.IsNullOrEmpty(text)) return b;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length > 3) throw new FormatException($"{at}: at most two are held with a control.");
        b.Control = Control(parts[^1], at);
        if (parts.Length > 1) b.With = Control(parts[0], at);
        if (parts.Length > 2) b.WithToo = Control(parts[1], at);
        return b;
    }

    static JsonNode WriteBinding(in InputBinding b)
    {
        if (b.IsEmpty) return null;
        string control = b.Control == 0 ? null : (b.With != 0 ? b.With + "+" : "") + (b.WithToo != 0 ? b.WithToo + "+" : "") + b.Control;
        var o = new JsonObject();
        if (control != null) o["control"] = control;
        if (b.Up != 0) o["up"] = b.Up.ToString();
        if (b.Down != 0) o["down"] = b.Down.ToString();
        if (b.Left != 0) o["left"] = b.Left.ToString();
        if (b.Right != 0) o["right"] = b.Right.ToString();
        if (b.Gesture != 0) o["gesture"] = b.Gesture.ToString();
        if (b.Time != 0) o["time"] = b.Time;
        if (b.DeadZone != 0) o["deadZone"] = b.DeadZone;
        if (b.MaxZone != 1) o["maxZone"] = b.MaxZone;
        if (b.Curve != 1) o["curve"] = b.Curve;
        if (b.Scale != 1) o["scale"] = b.Scale;
        if (b.ScaleY != b.Scale) o["scaleY"] = b.ScaleY;
        if (b.Invert) o["invert"] = true;
        if (b.InvertY) o["invertY"] = true;
        if (b.Rate) o["rate"] = true;
        return o.Count == 1 && control != null ? JsonValue.Create(control) : o;
    }
}
