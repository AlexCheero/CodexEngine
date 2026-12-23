using CodexEngine.Rendering;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>Particle files and their motion on the CPU, which is the shader's step for step.</summary>
static class ParticleTests
{
    const float Step = 1f / 60;

    static ParticleSimulation Playing(ParticleEmitter emitter, ParticleSpawn at, out ParticleLibrary library)
    {
        library = new ParticleLibrary();
        var effect = new ParticleEffect();
        effect.Emitters.Add(emitter);
        int n = library.Set("one", effect);
        var simulation = new ParticleSimulation(library);
        simulation.Play(n, at);
        return simulation;
    }

    [Test]
    public static void AFileFromBeforeTexturesReadsAndWritesTheSame()
    {
        const string Old = """
            {
              "Note": "sparks",
              "Emitters": [
                {
                  "Name": "sparks",
                  "Count": [14, 22],
                  "Speed": [3.5, 8.4],
                  "Life": [0.25, 0.6],
                  "Gravity": 9.81,
                  "Look": "Streak",
                  "Blend": "Additive",
                  "Color": "#ffaa46"
                }
              ]
            }

            """;
        var effect = ParticleJson.Parse(Old);
        Check.That(ParticleJson.Write(effect) == Old.ReplaceLineEndings("\n"), "nothing new is written into it: " + ParticleJson.Write(effect));
        var e = effect.Emitters[0];
        Check.That(e.Texture == "" && e.Soft == 0 && !e.HitScene, "it has no texture, hard edges and flies through");
        var card = Playing(e, ParticleSpawn.At(Vector3.Zero), out var library);
        card.Step(Step);
        Check.That(card.Cards[0].Page.X == 0 && library.Textures.Count == 0, "its cards name no texture");
    }

    [Test]
    public static void TheNewFieldsComeBackFromTheFile()
    {
        var effect = new ParticleEffect();
        effect.Emitters.Add(new ParticleEmitter { Texture = "Fire/smoke.png", Columns = 8, Rows = 4, Frames = ParticleFrames.Loop, Soft = .5f, Lit = .25f, HitScene = true, AnyAngle = false, Look = ParticleLook.Trail });
        var back = ParticleJson.Parse(ParticleJson.Write(effect)).Emitters[0];
        Check.That(back.Texture == "Fire/smoke.png" && back.Columns == 8 && back.Rows == 4 && back.Frames == ParticleFrames.Loop && back.Soft == .5f && back.Lit == .25f
            && back.HitScene && !back.AnyAngle && back.Look == ParticleLook.Trail, "all of them");
    }

    [Test]
    public static void ASheetRunsOnceOverALife()
    {
        var simulation = Playing(new ParticleEmitter { Count = new(1), Life = new(1), Texture = "a.png", Columns = 4, Rows = 2 }, ParticleSpawn.At(Vector3.Zero), out var library);
        float last = -1;
        for (int i = 0; i < 58; i++)
        {
            simulation.Step(Step);
            float picture = simulation.Cards[0].Page.Y;
            Check.That(picture >= last && picture <= 7, $"picture {picture} after {last}");
            last = picture;
        }
        Check.That(last > 6.9f && simulation.Cards[0].Page.X == 1, "to the last one");
        Check.That(((int)simulation.Cards[0].Page.Z & 63) == 4 && ((int)simulation.Cards[0].Page.Z >> 6 & 63) == 2 && (int)simulation.Cards[0].Page.Z >> 12 == 100, "four by two, fully lit");
        library.Set("two", library[0]);
        Check.That(library.Textures.Count == 1, "one texture named twice is one");
    }

    [Test]
    public static void ItBouncesOffAWall()
    {
        var at = ParticleSpawn.At(Vector3.Zero);
        at.Direction = Vector3.Right;
        var simulation = Playing(new ParticleEmitter { Count = new(1), Life = new(2), Speed = new(4), HitScene = true, Bounce = .5f, Friction = 1 }, at, out _);
        simulation.SetPlanes([new Plane(Vector3.Left, 1)]);
        float farthest = 0;
        int landed = 0;
        for (int i = 0; i < 60; i++)
        {
            simulation.Step(Step);
            farthest = MathF.Max(farthest, simulation.Cards[0].Place.X);
            landed += simulation.Landings.Length;
        }
        Check.That(farthest <= 1.0001f && farthest > .9f, $"as far as the wall: {farthest}");
        Check.That(simulation.Cards[0].Place.X < 0 && landed == 1, "and back past where it began, told once");
    }

    [Test]
    public static void ATrailKeepsTheWay()
    {
        var at = ParticleSpawn.At(Vector3.Zero);
        at.Direction = Vector3.Right;
        const int Slots = ParticleSimulation.WaySlots;
        var simulation = Playing(new ParticleEmitter { Count = new(1), Life = new(5), Speed = new(2), Look = ParticleLook.Trail, Stretch = .5f }, at, out _);
        for (int i = 0; i < 120; i++) simulation.Step(Step);
        var card = simulation.Cards[0];
        int passed = (int)card.Tail.Y;
        for (int back = 0; back < Slots - 1; back++)
        {
            float x = simulation.Ways[(int)card.Tail.X * Slots + (passed - back) % Slots].X;
            Check.Near(x, (passed - back) * .05f * 2, .01f, $"{back} places back");
        }
    }

    [Test]
    public static void PlayingAllocatesNothingOnceWarm()
    {
        var simulation = Playing(new ParticleEmitter { Rate = 200, Life = new(.3f), Speed = new(1), Look = ParticleLook.Trail, HitScene = true, Texture = "a.png" }, ParticleSpawn.At(Vector3.Zero), out _);
        simulation.SetPlanes([new Plane(Vector3.Up, .1f)]);
        var at = ParticleSpawn.At(Vector3.Zero);
        void Frame() { simulation.Stream(0, at, Step); simulation.Step(Step); }
        for (int i = 0; i < 200; i++) Frame();
        // (what it has room for may still grow by chance)
        int room = simulation.Room;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) Frame();
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before || simulation.Room != room, "no allocation");
    }
}
