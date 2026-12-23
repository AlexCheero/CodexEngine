using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.AI;

/// <summary>What a node of a behaviour tree does.</summary>
public enum BtKind : byte
{
    /// <summary>Its children in order, until one does not succeed.</summary>
    Sequence,
    /// <summary>Its children in order, until one does not fail: a list of priorities.</summary>
    Selector,
    /// <summary>All its children at once (16 at most): succeeds when <see cref="BtSpec.Count"/> of them have (0: all), fails when that cannot be any more.</summary>
    Parallel,
    /// <summary>Asks a registered condition. With a child it is a guard over it; alone it succeeds or fails.</summary>
    Condition,
    /// <summary>Holds with a chance of <see cref="BtSpec.A"/> (0..1), drawn when it is entered. With a child, a guard as Condition is.</summary>
    Chance,
    /// <summary>A registered action.</summary>
    Action,
    /// <summary>Busy for <see cref="BtSpec.A"/> seconds, or a time drawn between A and B; then it succeeds.</summary>
    Wait,
    /// <summary>The child's success is failure and the other way round.</summary>
    Invert,
    /// <summary>Succeeds, or fails, whatever the child does once it is done.</summary>
    Succeed, Fail,
    /// <summary>The child again and again, a round a tick: <see cref="BtSpec.Count"/> times (0: for ever), or until it comes to <see cref="BtSpec.Until"/>.</summary>
    Repeat,
    /// <summary>Fails for <see cref="BtSpec.A"/> seconds, or a time drawn between A and B, from when the child was last done or given up.</summary>
    Cooldown,
    /// <summary>Gives the child up, and fails, after <see cref="BtSpec.A"/> seconds.</summary>
    Timeout,
    /// <summary>Another tree in its place, by <see cref="BtSpec.Name"/>.</summary>
    Tree,
}

public enum BtStatus : byte { Failure, Success, Running }

/// <summary>What a condition gives up when its answer changes while something runs. It is asked each tick for that.</summary>
[Flags]
public enum BtAbort : byte
{
    None = 0,
    /// <summary>It no longer holds: what it guards (its child, or what follows it in its sequence) is given up.</summary>
    Self = 1,
    /// <summary>It holds now: a lower branch of the selector above is given up for the one it guards.</summary>
    Lower = 2,
    Both = 3,
}

/// <summary>The end that stops a <see cref="BtKind.Repeat"/> early.</summary>
public enum BtUntil : byte { Never, Success, Failure }

/// <summary>What the file or the code gives a condition or an action: a blackboard key, two numbers and a name, each as its function takes it.</summary>
public struct BtArgs
{
    /// <summary>The key's place on the <see cref="BtBoard"/>; -1: none was given.</summary>
    public int Key;
    public float A, B;
    public Symbol Text;
}

/// <summary>
/// A node as authored, in code or from a <c>*.tree.json</c> file. A <see cref="BtLibrary"/> makes a <see cref="BtTree"/> of it,
/// which is what runs. Which of the fields count depends on <see cref="Kind"/>.
/// </summary>
public sealed class BtSpec
{
    public BtKind Kind;
    /// <summary>The registered condition or action, or the tree.</summary>
    public string Name = "";
    /// <summary>For the condition or action: a key of the blackboard, and a text.</summary>
    public string Key = "", Text = "";
    /// <summary>Seconds, a chance, or what the condition or action takes them for.</summary>
    public float A, B;
    public int Count;
    public BtUntil Until;
    /// <summary>Condition: holds when the function says it does not.</summary>
    public bool Not;
    /// <summary>Condition: once it held it goes on holding for this many seconds, so that a tree does not flicker between branches.</summary>
    public float Hold;
    public BtAbort Abort;
    public List<BtSpec> Children = [];

    // ---------------------------------------------------------------- built in code
    static BtSpec Of(BtKind kind, params BtSpec[] children) => new() { Kind = kind, Children = [.. children] };
    public static BtSpec Sequence(params BtSpec[] children) => Of(BtKind.Sequence, children);
    public static BtSpec Selector(params BtSpec[] children) => Of(BtKind.Selector, children);
    /// <param name="needed">How many have to succeed; 0: all.</param>
    public static BtSpec Parallel(int needed, params BtSpec[] children) { var s = Of(BtKind.Parallel, children); s.Count = needed; return s; }
    /// <summary>A condition alone, or over a child.</summary>
    public static BtSpec If(string condition, BtSpec child = null, BtAbort abort = BtAbort.None, bool not = false, float hold = 0, string key = "", float a = 0, float b = 0, string text = "") =>
        new() { Kind = BtKind.Condition, Name = condition, Abort = abort, Not = not, Hold = hold, Key = key, A = a, B = b, Text = text, Children = child == null ? [] : [child] };
    public static BtSpec Do(string action, string key = "", float a = 0, float b = 0, string text = "") => new() { Kind = BtKind.Action, Name = action, Key = key, A = a, B = b, Text = text };
    public static BtSpec Chance(float chance, BtSpec child = null) => new() { Kind = BtKind.Chance, A = chance, Children = child == null ? [] : [child] };
    public static BtSpec Wait(float seconds, float most = 0) => new() { Kind = BtKind.Wait, A = seconds, B = most };
    public static BtSpec Invert(BtSpec child) => Of(BtKind.Invert, child);
    public static BtSpec Succeed(BtSpec child) => Of(BtKind.Succeed, child);
    public static BtSpec Fail(BtSpec child) => Of(BtKind.Fail, child);
    public static BtSpec Repeat(BtSpec child, int count = 0, BtUntil until = BtUntil.Never) => new() { Kind = BtKind.Repeat, Count = count, Until = until, Children = [child] };
    public static BtSpec Cooldown(BtSpec child, float seconds, float most = 0) => new() { Kind = BtKind.Cooldown, A = seconds, B = most, Children = [child] };
    public static BtSpec Timeout(BtSpec child, float seconds) => new() { Kind = BtKind.Timeout, A = seconds, Children = [child] };
    public static BtSpec Tree(string name) => new() { Kind = BtKind.Tree, Name = name };

    // ---------------------------------------------------------------- files
    /// <summary>
    /// Reads a node with its children: <c>{ "Kind": "Selector", "Children": [...] }</c>; one child may be written as
    /// <c>"Child": {...}</c>. Fields have the names above; what is left out has its default, a name not known is an error.
    /// </summary>
    public static BtSpec Parse(string text, string name = "tree")
    {
        try { return Read(JsonNode.Parse(text, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).AsObject()); }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException or JsonException) { throw new InvalidDataException($"{name}: {e.Message}", e); }
    }

    static BtSpec Read(JsonObject json)
    {
        var node = new BtSpec();
        if (!json.ContainsKey("Kind")) throw new InvalidDataException("a node has no Kind");
        foreach (var (key, value) in json)
        {
            if (value == null) throw new InvalidDataException($"{key} has no value");
            switch (key)
            {
                case "Note": break;
                case "Kind": node.Kind = Named<BtKind>(value); break;
                case "Name": node.Name = value.GetValue<string>(); break;
                case "Key": node.Key = value.GetValue<string>(); break;
                case "Text": node.Text = value.GetValue<string>(); break;
                case "A": node.A = value.GetValue<float>(); break;
                case "B": node.B = value.GetValue<float>(); break;
                case "Count": node.Count = value.GetValue<int>(); break;
                case "Until": node.Until = Named<BtUntil>(value); break;
                case "Not": node.Not = value.GetValue<bool>(); break;
                case "Hold": node.Hold = value.GetValue<float>(); break;
                case "Abort": node.Abort = Named<BtAbort>(value); break;
                case "Child": node.Children.Add(Read(value.AsObject())); break;
                case "Children": foreach (var child in value.AsArray()) node.Children.Add(Read(child.AsObject())); break;
                default: throw new InvalidDataException($"a node has no field {key}");
            }
        }
        return node;
    }

    static T Named<T>(JsonNode node) where T : struct, Enum =>
        Enum.TryParse<T>(node.GetValue<string>(), out var value) && Enum.IsDefined(value) ? value : throw new InvalidDataException($"no {typeof(T).Name[2..]} {node}");

    /// <summary>The node as a file holds it.</summary>
    public string Write() => ComponentJson.Text(Json());

    JsonObject Json()
    {
        var json = new JsonObject { ["Kind"] = Kind.ToString() };
        if (Name.Length > 0) json["Name"] = Name;
        if (Key.Length > 0) json["Key"] = Key;
        if (Text.Length > 0) json["Text"] = Text;
        if (A != 0) json["A"] = A;
        if (B != 0) json["B"] = B;
        if (Count != 0) json["Count"] = Count;
        if (Until != 0) json["Until"] = Until.ToString();
        if (Not) json["Not"] = true;
        if (Hold != 0) json["Hold"] = Hold;
        if (Abort != 0) json["Abort"] = Abort.ToString();
        if (Children.Count > 0) json["Children"] = new JsonArray(Children.Select(c => (JsonNode)c.Json()).ToArray());
        return json;
    }
}
