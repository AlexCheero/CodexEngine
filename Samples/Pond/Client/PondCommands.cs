using System.Globalization;
using CodexECS;
using CodexEngine.Audio;
using CodexEngine.Commands;
using CodexEngine.Dynamics;
using CodexEngine.Runtime.Entities;
using Vector3 = System.Numerics.Vector3;

namespace PondSample.Client;

/// <summary>The console's commands. The dev link offers the same ones in the editor.</summary>
sealed class PondCommands : ConsoleCommands
{
    readonly PondSession session;
    readonly AudioMixer mixer;
    readonly EcsFilter doors;

    public PondCommands(PondSession session, Func<string> save, Func<string> load, Action<int> tier, AudioMixer mixer)
    {
        this.session = session; this.mixer = mixer;
        doors = session.World.Filter().With<Door>().With<HingeJoint>().Build(gateSystem: false);
        Add("help", "help", "this list", (_, lines) => List(lines));
        Add("where", "where", "the walker's place", (_, lines) =>
        {
            var at = session.World.Get<LocalTransform>(session.Walker).Position;
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{at.X:0.0},{at.Y:0.0},{at.Z:0.0}"));
        });
        Add("goto", "goto [x y z]", "puts the walker there; without a place at the start", (words, lines) =>
        {
            if (words.Length == 0) { session.PutWalker(); return; }
            if (words.Length != 3) { lines.Add("goto takes three numbers"); return; }
            session.PutWalker(new Vector3(Number(words[0]), Number(words[1]), Number(words[2])), session.World.Get<Walker>(session.Walker).Yaw);
        });
        Add("spawn", "spawn <prefab>", "puts a prefab before the walker, a little above the ground", (words, lines) =>
        {
            string key = words.Length > 0 ? Array.Find(session.Prefabs.Keys(), k => Letters(k) == Letters(words[0])) : null;
            if (key is null or "Walker") { lines.Add("the prefabs: " + string.Join(", ", session.Prefabs.Keys().Where(k => k != "Walker"))); return; }
            ref readonly var who = ref session.World.Get<Walker>(session.Walker);
            var ahead = Vector3.Transform(-Vector3.UnitZ, System.Numerics.Quaternion.CreateFromAxisAngle(Vector3.UnitY, who.Yaw));
            var at = session.World.Get<LocalTransform>(session.Walker).Position + ahead * 2.5f + new Vector3(0, 1.2f, 0);
            Transforms.Set(session.World, session.Prefabs.Spawn(session.World, key), new LocalTransform { Position = at, Rotation = System.Numerics.Quaternion.Identity, Scale = 1 });
        });
        Add("gravity", "gravity [m/s2]", "how hard things fall (9.81)", (words, lines) =>
        {
            if (words.Length > 0) session.Physics.Gravity = new(0, -Number(words[0]), 0);
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{-session.Physics.Gravity.y:0.##} m/s2"));
        });
        Add("motor", "motor <newton metres>", "the strength of the doors", (words, lines) =>
        {
            if (words.Length == 0) { lines.Add("how strong?"); return; }
            float force = Math.Max(0, Number(words[0]));
            int count = 0;
            foreach (int id in doors) { session.World.Get<HingeJoint>(id).Motor.MaxForce = force; count++; }
            lines.Add($"{count} doors");
        });
        Add("volume", "volume <bus> [0..1]", "a bus of the mixer", (words, lines) =>
        {
            if (words.Length == 0 || mixer.Find(words[0]) is not { } bus) { lines.Add("the buses: " + string.Join(", ", mixer.Buses.Select(b => b.Name))); return; }
            if (words.Length > 1) bus.UserVolume = Math.Clamp(Number(words[1]), 0, 1);
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{bus.Name} {bus.UserVolume:0.##}"));
        });
        Add("tier", "tier <0..3>", "the picture: 0 the finest, 3 the fastest", (words, lines) =>
        {
            if (words.Length == 0 || !int.TryParse(words[0], out int wanted) || wanted is < 0 or > 3) { lines.Add("0, 1, 2 or 3"); return; }
            tier(wanted);
        });
        Add("save", "save", "writes the save slot", (_, lines) => lines.Add(save()));
        Add("load", "load", "reads it", (_, lines) => lines.Add(load()));
    }

    static float Number(string word) =>
        float.TryParse(word, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n) ? n : throw new FormatException($"{word} is no number");

    protected override IEnumerable<string> Options(ConsoleCommand command) => command.Name switch
    {
        "spawn" => session.Prefabs.Keys().Where(k => k != "Walker"),
        "volume" => mixer.Buses.Select(b => b.Name),
        _ => []
    };
}
