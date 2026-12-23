using CodexECS;

namespace CodexEngine.Runtime.Animation;

/// <summary>
/// The controllers and animation sets of a folder by their keys (<c>People/walker.animator.json</c> is <c>People/walker</c>), read when
/// first asked for. A service of the world; a controller keeps its number while the library lives, also when it is read again.
/// </summary>
public sealed class AnimatorLibrary
{
    readonly List<AnimatorProgram> programs = new();
    readonly Dictionary<string, int> numbers = new(StringComparer.Ordinal);
    readonly Dictionary<string, AnimationSet> sets = new(StringComparer.Ordinal);
    readonly Dictionary<Entities.Symbol, int> bySymbol = new();

    /// <summary>The folder read; null for a library filled by hand.</summary>
    public string Folder { get; }
    /// <summary>Goes up when a controller or a set changes.</summary>
    public int Version { get; private set; }

    public AnimatorLibrary(string folder = null) => Folder = folder;

    public string PathOf(string key, string extension) => Path.Combine(Folder ?? "", key + extension);

    public AnimationSet Set(string key)
    {
        if (sets.TryGetValue(key, out var set)) return set;
        if (Folder == null) throw new FileNotFoundException($"No animation set {key}");
        return sets[key] = AnimationSet.Load(PathOf(key, AnimationSet.Extension));
    }

    /// <summary>The number of a controller, read if it was not yet. The first call for one reads files: do it while loading.</summary>
    public int Find(string key)
    {
        if (numbers.TryGetValue(key, out int n)) return n;
        if (Folder == null) throw new FileNotFoundException($"No animator {key}");
        return Put(key, Read(key));
    }
    /// <summary>The same by a component's symbol, the key or the file, without making a string of it once known.</summary>
    public int Find(Entities.Symbol key)
    {
        if (bySymbol.TryGetValue(key, out int n)) return n;
        // (a component names the file: from the folder, with its ending)
        var name = key.ToString();
        return bySymbol[key] = Find(name.EndsWith(AnimatorFile.Extension, StringComparison.OrdinalIgnoreCase) ? name[..^AnimatorFile.Extension.Length] : name);
    }

    /// <summary>
    /// What a timeline's Parameter tracks set: give it to <see cref="Timelines.TimelineLibrary.Parameter"/>. An entity without an
    /// animator, or a machine without that parameter, is left alone.
    /// </summary>
    public void SetParameter(EcsWorld world, int entity, Entities.Symbol name, float value)
    {
        if (!world.Have<Animator>(entity)) return;
        ref var animator = ref world.Get<Animator>(entity);
        if (animator.Controller.IsEmpty) return;
        int at = this[Find(animator.Controller)].Parameter(name.ToString());
        if (at >= 0) animator[at] = value;
    }

    public AnimatorProgram this[int number] => programs[number];
    public int Count => programs.Count;

    /// <summary>Adds a set, or puts another in place of the one of that key; controllers over it are made again.</summary>
    public void Set(string key, AnimationSet set)
    {
        var made = new (int Number, AnimatorProgram Program)[programs.Count];
        int count = 0;
        for (int i = 0; i < programs.Count; i++) if (programs[i].File.Set == key) made[count++] = (i, new AnimatorProgram(programs[i].Name, programs[i].File, set));
        sets[key] = set;
        for (int i = 0; i < count; i++) programs[made[i].Number] = made[i].Program;
        Version++;
    }

    /// <summary>Adds a controller, or puts another in place of the one of that key (the editor's preview).</summary>
    public int Put(string key, AnimatorFile file) => Put(key, new AnimatorProgram(key, file, Set(file.Set)));

    int Put(string key, AnimatorProgram program)
    {
        Version++;
        if (numbers.TryGetValue(key, out int n)) { programs[n] = program; return n; }
        numbers[key] = n = programs.Count;
        programs.Add(program);
        return n;
    }

    AnimatorProgram Read(string key)
    {
        var file = AnimatorFile.Load(PathOf(key, AnimatorFile.Extension));
        return new AnimatorProgram(key, file, Set(file.Set));
    }

    /// <summary>Reads again every file that was read. One that does not read throws, and nothing changes. Not while a system runs.</summary>
    public void Reload()
    {
        if (Folder == null) return;
        var before = new Dictionary<string, AnimationSet>(sets, StringComparer.Ordinal);
        try
        {
            foreach (var key in before.Keys) if (File.Exists(PathOf(key, AnimationSet.Extension))) sets[key] = AnimationSet.Load(PathOf(key, AnimationSet.Extension));
            var read = new List<(int, AnimatorProgram)>();
            foreach (var (key, n) in numbers)
                read.Add((n, File.Exists(PathOf(key, AnimatorFile.Extension)) ? Read(key) : new AnimatorProgram(key, programs[n].File, Set(programs[n].File.Set))));
            foreach (var (n, program) in read) programs[n] = program;
        }
        catch { foreach (var (key, set) in before) sets[key] = set; throw; }
        Version++;
    }
}
