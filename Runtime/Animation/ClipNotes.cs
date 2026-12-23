using System.Text.Json;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Runtime.Animation;

/// <summary>What is said about one clip in place of what the set's own file says; null: as it has it.</summary>
public sealed class ClipNote
{
    public string Name = "";
    public bool? Loop, UseRootMotion;
    public AnimationEvent[] Events;
}

/// <summary>
/// What a hand says about the clips of an <see cref="AnimationSet"/>: which loop, whose root motion is used, their events. A text file
/// of its own beside the set (<c>walk.clips.json</c> beside <c>walk.cxanim</c>), so that making the set anew from its source leaves it
/// as it is. <see cref="AnimationSet.Load"/> reads both.
/// </summary>
public sealed class ClipNotes
{
    public const string Extension = ".clips.json";

    public string Note = "";
    public List<ClipNote> Clips = new();

    /// <summary>The notes' file of a set's.</summary>
    public static string PathOf(string set) => Path.ChangeExtension(set, null) + Extension;

    public static ClipNotes Parse(string text, string name = "clip notes")
    {
        try { return JsonSerializer.Deserialize<ClipNotes>(text, AnimatorFile.Format) ?? throw new InvalidDataException("empty"); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or InvalidDataException) { throw new InvalidDataException($"{name}: {e.Message}", e); }
    }
    public static ClipNotes Load(string path) => Parse(File.ReadAllText(path), path);
    public string ToText() => ComponentJson.Text(JsonSerializer.SerializeToNode(this, AnimatorFile.Format));
    public void Save(string path) => PrefabFile.SaveText(path, ToText());

    /// <summary>The clips as they are now, each whole: what <see cref="Difference"/> compares with.</summary>
    public static ClipNotes Of(AnimationSet set)
    {
        var all = new ClipNotes();
        foreach (var c in set.Clips) all.Clips.Add(new() { Name = c.Name, Loop = c.Loop, UseRootMotion = c.UseRootMotion, Events = c.Events.ToArray() });
        return all;
    }

    /// <summary>Puts the notes on the set's clips. Returns those for clips it does not have.</summary>
    public List<string> Apply(AnimationSet set)
    {
        var unknown = new List<string>();
        foreach (var n in Clips)
        {
            if (set.Find(n.Name) is not { } clip) { unknown.Add(n.Name); continue; }
            if (n.Loop is { } loop) clip.Loop = loop;
            if (n.UseRootMotion is { } use) clip.UseRootMotion = use;
            if (n.Events != null) clip.SetEvents(n.Events);
        }
        return unknown;
    }

    /// <summary>The notes that make <paramref name="own"/>, the clips as their file has them, what the set's clips are now.</summary>
    public static ClipNotes Difference(AnimationSet set, ClipNotes own, string note = "")
    {
        var notes = new ClipNotes { Note = note };
        foreach (var was in own.Clips)
        {
            if (set.Find(was.Name) is not { } clip) continue;
            var n = new ClipNote { Name = was.Name };
            if (clip.Loop != was.Loop) n.Loop = clip.Loop;
            if (clip.UseRootMotion != was.UseRootMotion) n.UseRootMotion = clip.UseRootMotion;
            if (!clip.Events.SequenceEqual(was.Events)) n.Events = clip.Events.ToArray();
            if (n.Loop != null || n.UseRootMotion != null || n.Events != null) notes.Clips.Add(n);
        }
        return notes;
    }
}
