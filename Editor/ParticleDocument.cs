using CodexEngine.Rendering;

namespace CodexEngine.Editor;

/// <summary>An open particle effect: what is edited, its file, and the steps back and forward (each the whole effect's text).</summary>
public sealed class ParticleDocument
{
    public readonly string Key, Path;
    public ParticleEffect Effect { get; private set; }
    /// <summary>The emitter being edited; -1 when there is none.</summary>
    public int Selected;

    readonly List<string> undo = new(), redo = new();
    string now, saved;
    bool touched;

    /// <param name="text">What it holds in place of its file's contents (changes left unsaved); null: the file's, or a new effect with no file.</param>
    public ParticleDocument(string folder, string key, string text = null)
    {
        Key = key;
        Path = ParticleLibrary.PathOf(folder, key);
        saved = File.Exists(Path) ? ParticleJson.Write(ParticleJson.Parse(File.ReadAllText(Path), key)) : null;
        Take(text ?? saved ?? ParticleJson.Write(Fresh()));
        if (Effect.Emitters.Count == 0) Selected = -1;
    }

    /// <summary>What a new effect starts as: something to see.</summary>
    static ParticleEffect Fresh()
    {
        var effect = new ParticleEffect();
        effect.Emitters.Add(FreshEmitter("puffs"));
        return effect;
    }

    public static ParticleEmitter FreshEmitter(string name) => new()
    {
        Name = name, Count = new(12), Scatter = new(.2f, 1), Size = new(.1f, .2f), Life = new(.8f, 1.4f), Drag = 1, FadeOut = .6f, FadeIn = .05f,
    };

    void Take(string text)
    {
        Effect = ParticleJson.Parse(text, Key);
        now = ParticleJson.Write(Effect);
        Selected = Math.Clamp(Selected, Effect.Emitters.Count == 0 ? -1 : 0, Effect.Emitters.Count - 1);
        touched = false;
    }

    public ParticleEmitter Emitter => Selected >= 0 && Selected < Effect.Emitters.Count ? Effect.Emitters[Selected] : null;
    public bool Dirty => touched || now != saved;
    public bool CanUndo => undo.Count > 0 || touched;
    public bool CanRedo => redo.Count > 0;

    /// <summary>Something in <see cref="Effect"/> was changed.</summary>
    public void Touch() => touched = true;

    /// <summary>Ends a change: what was touched since the last time is one step back.</summary>
    public void Settle()
    {
        if (!touched) return;
        touched = false;
        var text = ParticleJson.Write(Effect);
        if (text == now) return;
        undo.Add(now);
        redo.Clear();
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

    public void Save()
    {
        Settle();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
        var temporary = Path + ".tmp";
        File.WriteAllText(temporary, now);
        File.Move(temporary, Path, true);
        saved = now;
    }

    /// <summary>The file's contents again; undo brings back what was there.</summary>
    public void Reload()
    {
        if (!File.Exists(Path)) throw new FileNotFoundException($"{Key} was never saved");
        Settle();
        var text = ParticleJson.Write(ParticleJson.Parse(File.ReadAllText(Path), Key));
        if (text != now) { undo.Add(now); redo.Clear(); }
        Take(text);
        saved = now;
    }

    /// <summary>The effect as text when it differs from its file, else null.</summary>
    public string Pending() { Settle(); return now != saved ? now : null; }
    public string Now() { Settle(); return now; }

    // ---------------------------------------------------------------- the emitters
    string FreeName(string name)
    {
        int n = 2;
        var free = name;
        while (Effect.Emitters.Exists(e => e.Name == free)) free = $"{name} {n++}";
        return free;
    }

    public void Add()
    {
        Effect.Emitters.Add(FreshEmitter(FreeName("puffs")));
        Selected = Effect.Emitters.Count - 1;
        Touch();
    }

    public void Duplicate()
    {
        if (Emitter is not { } e) return;
        var copy = ParticleJson.Copy(e);
        copy.Name = FreeName(e.Name);
        Effect.Emitters.Insert(++Selected, copy);
        Touch();
    }

    public void Delete()
    {
        if (Emitter == null) return;
        Effect.Emitters.RemoveAt(Selected);
        Selected = Math.Min(Selected, Effect.Emitters.Count - 1);
        Touch();
    }

    /// <summary>Moves the selected emitter up or down the list: later ones are drawn over earlier ones of their blend.</summary>
    public void Move(int by)
    {
        int to = Selected + by;
        if (Emitter is not { } e || to < 0 || to >= Effect.Emitters.Count) return;
        Effect.Emitters.RemoveAt(Selected);
        Effect.Emitters.Insert(to, e);
        Selected = to;
        Touch();
    }
}
