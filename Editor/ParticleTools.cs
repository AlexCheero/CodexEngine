using System.Reflection;
using CodexEngine.Rendering;
using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

/// <summary>
/// Particle effects from the command line, with no window and no GPU (Docs/Particles.md): for scripts, agents and builds.
/// </summary>
static class ParticleTools
{
    /// <summary>Every field an effect's file may have: its section, type, default and what it does.</summary>
    public static int Fields()
    {
        Console.WriteLine("effect: Note (text), Cpu (bool: always moved on the CPU, so the game can read where it lands), Emitters ([...]), Preview ({...})");
        Show("emitter", typeof(ParticleEmitter), new ParticleEmitter());
        Show("preview (how the editor plays it; the game does not read it)", typeof(ParticlePreview), new ParticlePreview());
        return 0;

        static void Show(string title, Type type, object plain)
        {
            Console.WriteLine($"{title}:");
            string group = null;
            foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                var says = f.GetCustomAttribute<ParticleFieldAttribute>();
                if (says != null && says.Group != group) Console.WriteLine($"  -- {group = says.Group}");
                string kind = f.FieldType.IsEnum ? string.Join("|", Enum.GetNames(f.FieldType)) : f.FieldType == typeof(float) ? "number" : f.FieldType == typeof(bool) ? "bool"
                    : f.FieldType == typeof(string) ? "text" : f.FieldType == typeof(ParticleRange) ? "number or [min, max]" : f.FieldType == typeof(Vector3) ? "[x, y, z]"
                    : f.FieldType == typeof(Color) ? "#rrggbb[aa]" : f.FieldType == typeof(List<ParticleSizeKey>) ? "[[at 0..1, factor], ...]" : "[[at 0..1, #rrggbbaa], ...]";
                Console.WriteLine($"  {f.Name}: {kind} = {ParticleJson.Text(f.GetValue(plain))}  {says?.Help}");
            }
        }
    }

    /// <summary>
    /// Reads the effects (all, or those whose name begins with <paramref name="wanted"/>), plays each for a while on the CPU as its
    /// preview says and prints what it does. 1 when a file does not read or an effect shows nothing.
    /// </summary>
    public static int Check(string folder, string wanted)
    {
        int bad = 0, seen = 0;
        foreach (var key in ParticleLibrary.Keys(folder))
        {
            if (wanted != null && !key.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)) continue;
            seen++;
            try
            {
                var effect = ParticleJson.Parse(File.ReadAllText(ParticleLibrary.PathOf(folder, key)), key);
                foreach (var e in effect.Emitters)
                    if (e.Texture.Length > 0 && !File.Exists(Path.Combine(folder, e.Texture))) throw new InvalidDataException($"{e.Name}: no texture {e.Texture} in {folder}");
                var library = new ParticleLibrary();
                int number = library.Set(key, effect);
                var simulation = new ParticleSimulation(library, 65536);
                var spawn = effect.Preview.Spawn(0);
                float lasts = effect.Emitters.Where(e => e.Enabled).Select(e => e.Longest * effect.Preview.Life).DefaultIfEmpty().Max();
                const float Step = 1f / 60;
                int most = 0, landed = 0, shown = 0;
                Vector3 low = new(float.MaxValue), high = new(float.MinValue);
                simulation.Play(number, spawn);
                for (float t = 0; t < Math.Min(lasts, 20) + 1; t += Step)
                {
                    if (t < 1) simulation.Stream(number, spawn, Step);
                    simulation.Step(Step);
                    most = Math.Max(most, simulation.Alive);
                    landed += simulation.Landings.Length;
                    foreach (var card in simulation.Cards)
                    {
                        if (card.Place.W <= 0 || card.Color.W < .004f) continue;
                        shown++;
                        var at = new Vector3(card.Place.X, card.Place.Y, card.Place.Z);
                        low = Vector3.Min(low, at - new Vector3(card.Place.W)); high = Vector3.Max(high, at + new Vector3(card.Place.W));
                    }
                }
                var size = high - low;
                if (shown == 0) bad++;
                Console.WriteLine(shown == 0 ? $"BAD  {key}: nothing shows (no Count or Rate, no size or no alpha)"
                    : $"ok   {key}: {effect.Emitters.Count} emitters, at most {most} alive, {lasts:0.##} s, reaches {size.X:0.##} x {size.Y:0.##} x {size.Z:0.##} m, {landed} landed{(effect.Cpu ? ", on the CPU" : "")}");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException) { bad++; Console.WriteLine($"BAD  {key}: {e.Message}"); }
        }
        if (seen == 0) { Console.WriteLine($"no effects{(wanted == null ? "" : $" named {wanted}...")} in {folder}"); return 1; }
        Console.WriteLine($"{seen} effects, {bad} bad");
        return bad == 0 ? 0 : 1;
    }
}
