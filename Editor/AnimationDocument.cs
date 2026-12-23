using CodexEngine.Runtime.Animation;

namespace CodexEngine.Editor;

/// <summary>An open animation file: its text, and the steps back and forward (each the whole text).</summary>
public abstract class AnimationDocument
{
    /// <summary>Its file from the content folder, by which the lists and the unsaved copies name it.</summary>
    public readonly string Key;
    /// <summary>The file SAVE writes.</summary>
    public readonly string Path;
    readonly List<string> undo = new(), redo = new();
    protected string now, saved;
    bool touched;

    protected AnimationDocument(string key, string path) { Key = key; Path = path; }

    protected abstract string Text();
    protected abstract void Read(string text);

    protected void Take(string text) { Read(text); now = Text(); touched = false; }

    public bool Dirty => touched || now != saved;
    public bool CanUndo => undo.Count > 0 || touched;
    public bool CanRedo => redo.Count > 0;
    /// <summary>Something in it was changed.</summary>
    public void Touch() => touched = true;

    /// <summary>Ends a change: what was touched since the last time is one step back.</summary>
    public void Settle()
    {
        if (!touched) return;
        touched = false;
        var text = Text();
        if (text == now) return;
        undo.Add(now); redo.Clear();
        now = text;
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);
    void Step(List<string> from, List<string> to)
    {
        Settle();
        if (from.Count == 0) return;
        var text = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(now);
        Take(text);
    }

    public virtual void Save()
    {
        Settle();
        Runtime.Entities.PrefabFile.SaveText(Path, now);
        saved = now;
    }

    /// <summary>The file's contents again; undo brings back what was there.</summary>
    public void Reload()
    {
        Settle();
        var before = now;
        Take(FromFile());
        saved = now;
        if (before != now) { undo.Add(before); redo.Clear(); }
    }
    protected abstract string FromFile();

    /// <summary>Its text when it differs from its file, else null.</summary>
    public string Pending() { Settle(); return now != saved ? now : null; }
    public string Now() { Settle(); return now; }
}

/// <summary>
/// An animation set. What is edited are the clips' flags and events, kept as <see cref="ClipNotes"/> beside the set: its own file is
/// made by an import and is never written here.
/// </summary>
public sealed class ClipsDocument : AnimationDocument
{
    readonly string file;
    ClipNotes own;
    string note = "";
    public AnimationSet Set { get; private set; }
    /// <summary>Clips the notes speak of and the set does not have.</summary>
    public List<string> Unknown { get; private set; } = [];

    /// <param name="text">The notes in place of their file's (changes left unsaved), or null.</param>
    public ClipsDocument(string content, string key, string text = null) : base(key, ClipNotes.PathOf(System.IO.Path.Combine(content, key)))
    {
        file = System.IO.Path.Combine(content, key);
        Fresh();
        Take(FromFile());
        saved = now;
        if (text != null) Take(text);
    }

    void Fresh() { Set = AnimationSet.LoadPlain(file); own = ClipNotes.Of(Set); }

    protected override string FromFile() => File.Exists(Path) ? File.ReadAllText(Path) : new ClipNotes().ToText();
    protected override string Text() => ClipNotes.Difference(Set, own, note).ToText();
    protected override void Read(string text)
    {
        var notes = ClipNotes.Parse(text, Path);
        own.Apply(Set);
        note = notes.Note;
        Unknown = notes.Apply(Set);
    }

    /// <summary>The set was made anew: it is read again, and what was said about its clips is kept.</summary>
    public void SetChanged()
    {
        var text = Now();
        Fresh();
        Take(text);
    }

    public override void Save()
    {
        base.Save();
        // (nothing said: no file)
        if (note.Length == 0 && ClipNotes.Difference(Set, own).Clips.Count == 0) File.Delete(Path);
        Unknown.Clear();
    }

    /// <summary>The clip says what its set's own file does.</summary>
    public void Revert(AnimationClip clip)
    {
        var was = own.Clips.Find(c => c.Name == clip.Name);
        clip.Loop = was.Loop.Value; clip.UseRootMotion = was.UseRootMotion.Value; clip.SetEvents(was.Events);
        Touch();
    }
    public bool Noted(AnimationClip clip)
    {
        var was = own.Clips.Find(c => c.Name == clip.Name);
        return was != null && (clip.Loop != was.Loop || clip.UseRootMotion != was.UseRootMotion || !clip.Events.SequenceEqual(was.Events));
    }
}

/// <summary>A state machine (<c>*.animator.json</c>). Renaming and deleting go through here, so that what names the thing follows.</summary>
public sealed class MachineDocument : AnimationDocument
{
    public AnimatorFile File { get; private set; }

    /// <param name="fresh">What it is when it has no file yet.</param>
    public MachineDocument(string content, string key, string text = null, AnimatorFile fresh = null) : base(key, System.IO.Path.Combine(content, key))
    {
        bool there = System.IO.File.Exists(Path);
        if (there || fresh == null && text == null) { Take(FromFile()); saved = now; if (text != null) Take(text); }
        else Take(text ?? fresh.ToText());
    }

    protected override string FromFile() => System.IO.File.ReadAllText(Path);
    protected override string Text() => File.ToText();
    protected override void Read(string text) => File = AnimatorFile.Parse(text, Path);

    public static string FreeName(string name, Func<string, bool> taken)
    {
        var free = name;
        for (int n = 2; taken(free); n++) free = $"{name} {n}";
        return free;
    }

    IEnumerable<AnimatorMotion> Motions() => File.Layers.SelectMany(l => l.States).SelectMany(s => Within(s.Motion));
    static IEnumerable<AnimatorMotion> Within(AnimatorMotion m) => m.Children.SelectMany(c => Within(c.Motion)).Prepend(m);

    public void RenameParameter(AnimatorParameter p, string to)
    {
        string was = p.Name;
        p.Name = to;
        void Follow(ref string name) { if (name == was) name = to; }
        foreach (var m in Motions())
        {
            Follow(ref m.X); Follow(ref m.Y);
            foreach (var c in m.Children) Follow(ref c.Parameter);
        }
        foreach (var l in File.Layers)
        {
            Follow(ref l.WeightParameter);
            foreach (var s in l.States) Follow(ref s.SpeedParameter);
            foreach (var t in l.Transitions) foreach (var w in t.When) Follow(ref w.Parameter);
        }
        Touch();
    }

    public void RenameState(AnimatorLayer layer, AnimatorStateData state, string to)
    {
        string was = state.Name;
        state.Name = to;
        if (layer.Default == was) layer.Default = to;
        foreach (var t in layer.Transitions) { if (t.From == was) t.From = to; if (t.To == was) t.To = to; }
        Touch();
    }

    public void RenameMask(AnimatorMask mask, string to)
    {
        foreach (var l in File.Layers) if (l.Mask == mask.Name) l.Mask = to;
        mask.Name = to;
        Touch();
    }

    /// <summary>The state goes with every transition from it and to it.</summary>
    public void DeleteState(AnimatorLayer layer, AnimatorStateData state)
    {
        layer.States.Remove(state);
        layer.Transitions.RemoveAll(t => t.From == state.Name || t.To == state.Name);
        if (layer.Default == state.Name) layer.Default = "";
        Touch();
    }

    public AnimatorStateData AddState(AnimatorLayer layer, string name, string clip, System.Numerics.Vector2 at)
    {
        var state = new AnimatorStateData { Name = FreeName(name, n => layer.States.Exists(s => s.Name == n)), Motion = new() { Clip = clip }, At = at };
        layer.States.Add(state);
        Touch();
        return state;
    }

    public AnimatorTransition AddTransition(AnimatorLayer layer, string from, string to)
    {
        // (with neither a condition nor an exit time it would not be one: at first it goes when the state is through)
        var t = new AnimatorTransition { From = from, To = to, ExitTime = 1 };
        layer.Transitions.Add(t);
        Touch();
        return t;
    }
}
