using CodexEngine.Editor;
using CodexEngine.Runtime.Entities;
using CodexEngine.Timelines;

namespace CodexEngine.Tests;

/// <summary>The editor's side of a timeline: keys stay in order as they are moved, and every change is one step back.</summary>
static class TimelineDocumentTests
{
    static TimelineDocument New(string folder) => new(new ComponentCatalog(typeof(TimelinePlayer).Assembly), folder, "Timelines/arrival");
    static string Times(TimelineDocument d) => string.Join(" ", d.Keys.Select(k => k.At.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)));

    static void With(Action<TimelineDocument, string> test)
    {
        string folder = Directory.CreateTempSubdirectory("codex-timeline").FullName;
        try { test(New(folder), folder); }
        finally { Directory.Delete(folder, true); }
    }

    [Test]
    public static void KeysStayInOrderAsOneIsDragged() => With((d, _) =>
    {
        d.Add(TimelineTrackKind.Parameter);
        d.Put(TimelineKey.Of(1, 10f)); d.Put(TimelineKey.Of(3, 30f)); d.Put(TimelineKey.Of(2, 20f));
        Check.That(Times(d) == "1 2 3" && d.Item == 1, $"in order, the new one selected: {Times(d)}, {d.Item}");
        d.Shift(4);
        Check.That(Times(d) == "1 3 4" && d.Item == 2 && d.Keys[2].Value.X == 20, $"dragged past another: {Times(d)}, {d.Item}");
        d.Shift(-1);
        Check.That(Times(d) == "0 1 3" && d.Item == 0, $"not before the start: {Times(d)}, {d.Item}");
        d.Put(TimelineKey.Of(1, 11f));
        Check.That(Times(d) == "0 1 3" && d.Keys[1].Value.X == 11, "one at the same time is replaced");
        d.Shift(3);
        Check.That(Times(d) == "0 1 3" && d.Item == 1, $"none is dropped onto another: {Times(d)}");
        d.Shift(-2);
        Check.That(Times(d) == "0 1 3" && d.Item == 1, $"nor pushed onto one at the start: {Times(d)}");
        d.Shift(5);
        Check.That(Times(d) == "0 3 5" && d.Item == 2 && d.Keys[2].Value.X == 11, $"but past it: {Times(d)}");
    });

    [Test]
    public static void StepsAndTheFile() => With((d, folder) =>
    {
        d.Add(TimelineTrackKind.Shots);
        d.Settle();
        d.Put(new TimelineClip { At = 1, Length = 2, Name = "Camera" });
        d.Settle();
        d.Undo();
        Check.That(d.Selected.Clips.Count == 0 && d.CanRedo, "undone");
        d.Redo();
        Check.That(d.Selected.Clips.Count == 1 && d.Dirty, "done again");
        d.Save();
        Check.That(!d.Dirty && New(folder).Asset.Tracks[0].Clips[0].Name == "Camera", "read from its file");
        d.Track = 0; d.Item = -1;
        d.Delete();
        Check.That(d.Asset.Tracks.Count == 0 && d.Selected == null && d.Pending() != null, "the track is gone, and that is not saved");
    });
}
