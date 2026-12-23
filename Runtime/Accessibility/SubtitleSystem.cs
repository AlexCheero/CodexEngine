using System;
using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Accessibility;

/// <summary>On a <see cref="Subtitle"/> nobody tends: <see cref="SubtitleSystem"/> counts its time and deletes it when it is over.</summary>
[NotAuthored]
public struct SubtitleAlone : IComponent { }

/// <summary>A line to show now.</summary>
public struct SubtitleLine
{
    /// <summary>The entity with its <see cref="Subtitle"/>; the same number is the same line.</summary>
    public int Id;
    public Symbol Text, Speaker;
    /// <summary>In the order they began.</summary>
    public int Order;
    public bool Caption;
    public Entity Source;
}

/// <summary>The lines to show, the oldest first: what draws the subtitles reads this and nothing else. A service of the world.</summary>
public sealed class SubtitleBoard
{
    readonly SubtitleLine[] lines;
    /// <summary>Seconds passed since the last tick: whoever ticks the world sets it.</summary>
    public float Step;
    public int Count { get; internal set; }
    /// <summary>Changes when the lines do.</summary>
    public int Revision { get; internal set; }
    internal int Begun;
    /// <param name="most">How many are shown at once: more push the oldest out.</param>
    public SubtitleBoard(int most = 3) => lines = new SubtitleLine[most];
    public ReadOnlySpan<SubtitleLine> Lines => lines.AsSpan(0, Count);
    internal SubtitleLine[] All => lines;
}

public static class Subtitles
{
    /// <summary>Shows a line for a time; <paramref name="length"/> 0: as long as reading it takes, by the text as given.</summary>
    /// <param name="text">A key of the game's text table, or the text itself.</param>
    public static int Say(EcsWorld world, Symbol text, Symbol speaker = default, float length = 0, Entity source = default, bool caption = false)
    {
        int id = world.Create();
        world.Add(id, new Subtitle { Text = text, Speaker = speaker, Source = source, Caption = caption, Length = length > 0 ? length : ReadingTime(text.ToString().Length) });
        world.Add<SubtitleAlone>(id);
        return id;
    }

    /// <summary>Seconds to read so many letters: 15 a second, and a moment to notice them.</summary>
    public static float ReadingTime(int letters) => Math.Clamp(.8f + letters / 15f, 1.5f, 12);
}

/// <summary>
/// Puts the <see cref="Subtitle"/>s there are on the <see cref="SubtitleBoard"/>, as the <see cref="AccessibilitySettings"/>
/// allow (without that service: all but captions), and ends those that are on their own. In the main pipeline of the world that is drawn.
/// </summary>
[System(ESystemCategory.LateUpdate)]
public sealed class SubtitleSystem : EcsSystem
{
    readonly SubtitleBoard board;
    readonly AccessibilitySettings settings;
    readonly EcsFilter all, alone;

    public SubtitleSystem(EcsWorld world)
    {
        board = world.Service<SubtitleBoard>();
        world.TryService(out settings);
        // (ticked with none there too: the board has to be cleared)
        all = world.Filter().With<Subtitle>().Build(gateSystem: false);
        alone = world.Filter().With<Subtitle>().With<SubtitleAlone>().Build(gateSystem: false);
    }

    public override void Tick(EcsWorld world)
    {
        foreach (int id in alone)
        {
            ref var line = ref world.Get<Subtitle>(id);
            line.Time += board.Step;
            if (line.Length > 0 && line.Time >= line.Length) world.Delete(id);
        }
        // (a number is used again for another entity once its line is gone)
        for (int i = 0; i < pushed.Length; i++)
            if (pushed[i].Id != 0 && !(world.IsIdValid(pushed[i].Id) && world.Have<Subtitle>(pushed[i].Id) && world.Get<Subtitle>(pushed[i].Id).Text.Equals(pushed[i].Text))) pushed[i] = default;
        var lines = board.All;
        int count = 0;
        bool changed = false;
        // Those that still last keep their order and place.
        for (int i = 0; i < board.Count; i++)
        {
            int id = lines[i].Id;
            bool stays = world.IsIdValid(id) && world.Have<Subtitle>(id) && world.Get<Subtitle>(id) is var line && line.Text.Equals(lines[i].Text) && Shown(in line);
            if (stays) lines[count++] = lines[i]; else changed = true;
        }
        foreach (int id in all)
        {
            ref readonly var line = ref world.Get<Subtitle>(id);
            if (!Shown(in line) || On(id, count) || Pushed(id)) continue;
            if (count == lines.Length) { pushed[next++ & 15] = (lines[0].Id, lines[0].Text); Array.Copy(lines, 1, lines, 0, --count); }
            lines[count++] = new SubtitleLine { Id = id, Text = line.Text, Speaker = line.Speaker, Caption = line.Caption, Source = line.Source, Order = board.Begun++ };
            changed = true;
        }
        board.Count = count;
        if (changed) board.Revision++;
    }

    // Lines pushed out while they last do not come back for those that pushed them.
    readonly (int Id, Symbol Text)[] pushed = new (int, Symbol)[16];
    int next;
    bool Pushed(int id) { for (int i = 0; i < pushed.Length; i++) if (pushed[i].Id == id) return true; return false; }

    bool On(int id, int count) { for (int i = 0; i < count; i++) if (board.All[i].Id == id) return true; return false; }
    bool Shown(in Subtitle line) => settings == null ? !line.Caption : line.Caption ? settings.Captions : settings.Subtitles;
}
