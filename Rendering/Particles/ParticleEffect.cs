using Microsoft.Xna.Framework;

namespace CodexEngine.Rendering;

/// <summary>Where an emitter's particles are born, about the place the effect is played at.</summary>
public enum ParticleShape : byte { Point, Sphere, Box, Disc, Ring }

/// <summary>
/// How a particle is drawn. Puff: a soft disc facing the eye. Streak: a ribbon from where it was to where it is. Card: a
/// flat piece that turns and tumbles in the air and lies flat on the ground. Wings: two beating wings (a bird). Trail: a ribbon
/// along the very way it took.
/// </summary>
public enum ParticleLook : byte { Puff, Streak, Card, Wings, Trail }

/// <summary>Over what is behind it, or added to it as light.</summary>
public enum ParticleBlend : byte { Alpha, Additive }

/// <summary>Which picture of its sheet a particle shows. Life: all of them, once over its life. Loop: round and round. One: any one, the whole time.</summary>
public enum ParticleFrames : byte { Life, Loop, One }

/// <summary>A number drawn anew for each particle, between two ends.</summary>
public struct ParticleRange
{
    public float Min, Max;
    public ParticleRange(float min, float max) { Min = min; Max = max; }
    public ParticleRange(float both) { Min = Max = both; }
}

/// <summary>A point of a curve over a particle's life (0 its birth, 1 its end).</summary>
public struct ParticleSizeKey { public float At, Value; }

/// <summary>A point of a colour gradient over a particle's life.</summary>
public struct ParticleColorKey { public float At; public Color Color; }

/// <summary>What the editor shows a field as: its section, its help, and how far a pixel of dragging takes it.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ParticleFieldAttribute(string group, string help) : Attribute
{
    public string Group { get; } = group;
    public string Help { get; } = help;
    public float Step { get; set; } = .01f;
    public float Min { get; set; } = -1000;
    public float Max { get; set; } = 1000;
}

/// <summary>
/// One source of particles in a <see cref="ParticleEffect"/>: how many, where they are born, how they move and how they
/// look. Metres, seconds. What plays the effect scales it as a whole (<see cref="ParticleSpawn"/>).
/// </summary>
public sealed class ParticleEmitter
{
    public string Name = "emitter";
    public bool Enabled = true;

    [ParticleField("EMISSION", "Particles thrown each time the effect is played", Step = .2f, Min = 0, Max = 20000)] public ParticleRange Count;
    [ParticleField("EMISSION", "Particles a second while the effect is streamed", Step = .5f, Min = 0, Max = 20000)] public float Rate;
    [ParticleField("EMISSION", "How often the emitter takes part when the effect is played: 1 always, .33 one time in three", Min = 0, Max = 1)] public float Chance = 1;
    [ParticleField("EMISSION", "Seconds after the effect is played before the first particle", Min = 0, Max = 60)] public float Delay;
    [ParticleField("EMISSION", "Seconds over which Count is spread; 0: all at once", Min = 0, Max = 60)] public float Duration;

    [ParticleField("PLACE", "Where particles are born. Disc and Ring lie level")] public ParticleShape Shape;
    [ParticleField("PLACE", "Half the shape's size along x, y and z (a radius for the round ones)", Min = 0, Max = 200)] public Vector3 Extent;
    [ParticleField("PLACE", "The shape's middle, from where the effect is played")] public Vector3 Offset;
    [ParticleField("PLACE", "A sphere's skin only, not its inside")] public bool Surface;
    [ParticleField("PLACE", "The upper half of a sphere only")] public bool UpperHalf;

    [ParticleField("MOTION", "Speed along the effect's direction (m/s)")] public ParticleRange Speed;
    [ParticleField("MOTION", "How far that direction strays: 0 not at all, .5 a cone, 1 and more nearly any way", Min = 0, Max = 20)] public float Spread;
    [ParticleField("MOTION", "Speed any way at all (m/s)")] public ParticleRange Scatter;
    [ParticleField("MOTION", "Speed straight up (m/s)")] public ParticleRange Rise;
    [ParticleField("MOTION", "Speed away from the shape's middle (m/s)")] public ParticleRange Outward;
    [ParticleField("MOTION", "How much of the velocity of what plays the effect a particle keeps", Min = -10, Max = 10)] public float Inherit = 1;

    [ParticleField("LIFE AND SIZE", "Seconds a particle lives", Min = .01f, Max = 120)] public ParticleRange Life = new(1);
    [ParticleField("LIFE AND SIZE", "Size at birth (m): a puff's radius, half a card's or a streak's width, a wing's length", Step = .002f, Min = 0, Max = 100)] public ParticleRange Size = new(.1f);
    [ParticleField("LIFE AND SIZE", "Metres it grows a second (it shrinks below 0)", Step = .005f)] public ParticleRange Grow;
    [ParticleField("LIFE AND SIZE", "What its size at birth is multiplied by over its life; empty: 1")] public List<ParticleSizeKey> SizeOverLife = new();

    [ParticleField("FORCES", "How fast the air takes its speed (a second)", Min = 0, Max = 100)] public float Drag;
    [ParticleField("FORCES", "How fast it falls faster (m/s2): 9.81 a stone; below 0 it rises", Step = .05f)] public float Gravity;
    [ParticleField("FORCES", "How hard eddies in the air push it (m/s2)", Min = 0, Max = 200)] public float Turbulence;
    [ParticleField("FORCES", "How wide those eddies are (m)", Min = .01f, Max = 100)] public float Eddy = 1;
    [ParticleField("FORCES", "Sideways swaying as it falls, like paper (m/s)", Min = 0, Max = 20)] public float Sway;

    [ParticleField("GROUND", "It meets the ground under the effect (a level height what plays it gives)")] public bool Collide;
    [ParticleField("GROUND", "How much of its fall a bounce gives back", Min = 0, Max = 1)] public float Bounce = .3f;
    [ParticleField("GROUND", "How much of its sideways speed a bounce leaves", Min = 0, Max = 1)] public float Friction = .5f;
    [ParticleField("GROUND", "Bounces before it lies still", Step = .05f, Min = 0, Max = 20)] public float Bounces = 2;
    [ParticleField("GROUND", "Seconds it lives on after touching the ground; below 0: its whole life, 0: gone at once", Min = -1, Max = 60)] public float AfterGround = -1;

    [ParticleField("SCENE", "It meets what the last picture shows (on the GPU only) and the planes the game gives, and bounces as on the ground. What is out of sight is not hit")] public bool HitScene;

    [ParticleField("SPIN", "How fast it turns (radians a second)", Step = .1f)] public ParticleRange Spin;
    [ParticleField("SPIN", "How much a card narrows as it tumbles: 0 not at all, 1 down to its edge", Min = 0, Max = 1)] public float Tumble;

    [ParticleField("LOOK", "Puff: a soft disc. Streak: a ribbon along its way. Card: a flat piece. Wings: a bird. Trail: a ribbon along the way it took, its end Aspect as wide")] public ParticleLook Look;
    [ParticleField("LOOK", "Alpha: over what is behind. Additive: light added to it")] public ParticleBlend Blend;
    [ParticleField("LOOK", "Each particle's colour lies between this one and the next")] public Color Color = Color.White;
    [ParticleField("LOOK", "The other end of the colours")] public Color Color2 = Color.White;
    [ParticleField("LOOK", "What that colour is multiplied by over its life; empty: white")] public List<ParticleColorKey> ColorOverLife = new();
    [ParticleField("LOOK", "Seconds to show fully after birth", Min = 0, Max = 60)] public float FadeIn;
    [ParticleField("LOOK", "Seconds to fade at the end of its life", Min = 0, Max = 60)] public float FadeOut;
    [ParticleField("LOOK", "How bright: above 1 a light glows past white", Step = .02f, Min = 0, Max = 100)] public float Brightness = 1;
    [ParticleField("LOOK", "How much of a puff's or a streak's width is soft edge: 1 all of it, 0 none", Min = 0, Max = 1)] public float Softness = 1;
    [ParticleField("LOOK", "Additive only: a white-hot middle, tighter the higher; 0: none", Step = .05f, Min = 0, Max = 50)] public float Core;
    [ParticleField("LOOK", "Shines only now and then as it turns (glass)")] public bool Twinkle;
    [ParticleField("LOOK", "How many seconds of its way a streak or a trail shows", Step = .001f, Min = 0, Max = 2)] public float Stretch = .03f;
    [ParticleField("LOOK", "A card's height to its width, and a textured puff's", Min = 0, Max = 10)] public float Aspect = 1;
    [ParticleField("LOOK", "Never drawn thinner than this many pixels (it dims instead)", Min = 0, Max = 20)] public float MinPixels;
    [ParticleField("LOOK", "How much a frame with light of its own lights an alpha particle: 1 as a surface, 0 its bare colour. A game's own drawing may not ask", Min = 0, Max = 1)] public float Lit = 1;
    [ParticleField("LOOK", "Metres over which it goes out before what it cuts into and before the eye; 0: a hard cut. Needs the scene's depth when drawn", Min = 0, Max = 20)] public float Soft;

    [ParticleField("TEXTURE", "A picture from the effects' folder (Fire/smoke.png), colour and alpha; the colours multiply it. Empty: none")] public string Texture = "";
    [ParticleField("TEXTURE", "Pictures side by side in it", Step = .05f, Min = 1, Max = 63)] public float Columns = 1;
    [ParticleField("TEXTURE", "Rows of pictures in it", Step = .05f, Min = 1, Max = 63)] public float Rows = 1;
    [ParticleField("TEXTURE", "Life: all of them once over its life. Loop: round and round from any one. One: any one, the whole time")] public ParticleFrames Frames;
    [ParticleField("TEXTURE", "Loop: pictures a second", Step = .2f, Min = 0, Max = 240)] public float FrameRate = 24;
    [ParticleField("TEXTURE", "Each picture goes over into the next instead of jumping")] public bool BlendFrames = true;
    [ParticleField("TEXTURE", "Born turned any way; off: upright (flames)")] public bool AnyAngle = true;

    /// <summary>The longest a particle of it can be alive after the effect is played.</summary>
    public float Longest => Delay + Duration + Math.Max(Life.Min, Life.Max);

    /// <summary>The curve's value at a share of the life.</summary>
    public float SizeAt(float t)
    {
        if (SizeOverLife.Count == 0) return 1;
        for (int i = 0; i < SizeOverLife.Count; i++)
            if (t <= SizeOverLife[i].At)
            {
                if (i == 0) return SizeOverLife[0].Value;
                var (a, b) = (SizeOverLife[i - 1], SizeOverLife[i]);
                return MathHelper.Lerp(a.Value, b.Value, b.At > a.At ? (t - a.At) / (b.At - a.At) : 1);
            }
        return SizeOverLife[^1].Value;
    }

    /// <summary>The gradient's colour at a share of the life (0 to 1 a channel).</summary>
    public Vector4 ColorAt(float t)
    {
        if (ColorOverLife.Count == 0) return Vector4.One;
        for (int i = 0; i < ColorOverLife.Count; i++)
            if (t <= ColorOverLife[i].At)
            {
                if (i == 0) return ColorOverLife[0].Color.ToVector4();
                var (a, b) = (ColorOverLife[i - 1], ColorOverLife[i]);
                return Vector4.Lerp(a.Color.ToVector4(), b.Color.ToVector4(), b.At > a.At ? (t - a.At) / (b.At - a.At) : 1);
            }
        return ColorOverLife[^1].Color.ToVector4();
    }
}

/// <summary>
/// How the editor plays an effect: what the game would give it (<see cref="ParticleSpawn"/>), so it looks there as it does
/// in play. The game does not read it.
/// </summary>
public sealed class ParticlePreview
{
    [ParticleField("PREVIEW", "Seconds between two plays; 0: only with RESTART", Min = 0, Max = 60)] public float Every = 2;
    [ParticleField("PREVIEW", "Where it is played")] public Vector3 Position = new(0, 1, 0);
    [ParticleField("PREVIEW", "Its direction")] public Vector3 Direction = Vector3.Up;
    [ParticleField("PREVIEW", "The velocity of what plays it (m/s)")] public Vector3 Velocity;
    [ParticleField("PREVIEW", "The emitters' shapes are stretched by this")] public Vector3 Extent = Vector3.One;
    [ParticleField("PREVIEW", "Multiplies the colours")] public Color Tint = Color.White;
    [ParticleField("PREVIEW", "Multiplies sizes and growth", Min = 0, Max = 100)] public float Size = 1;
    [ParticleField("PREVIEW", "Multiplies lives", Min = .01f, Max = 100)] public float Life = 1;
    [ParticleField("PREVIEW", "Multiplies speeds (not the velocity kept)", Min = 0, Max = 100)] public float Speed = 1;
    [ParticleField("PREVIEW", "Multiplies counts and rates", Min = 0, Max = 100)] public float Count = 1;

    /// <summary>What it is played with, over ground at a height.</summary>
    public ParticleSpawn Spawn(float ground) => new()
    {
        Position = Position, Direction = Direction.LengthSquared() > 1e-6f ? Vector3.Normalize(Direction) : Vector3.Up, Velocity = Velocity, Extent = Extent,
        Ground = ground, Tint = Tint.ToVector4(), Size = Size, Life = Life, Speed = Speed, Count = Count,
    };
}

/// <summary>
/// An effect: its emitters, played together (explosion: a flash, fire, smoke). Plain data without the GPU, kept in
/// <c>&lt;key&gt;.particles.json</c> (<see cref="ParticleJson"/>) and edited in the Codex editor; drawn by a <see cref="ParticleSystem"/>.
/// </summary>
public sealed class ParticleEffect
{
    public string Note = "";
    /// <summary>Always moved on the CPU: the game reads back where its particles land (<see cref="ParticleSystem.Landings"/>). Few particles only.</summary>
    public bool Cpu;
    public List<ParticleEmitter> Emitters = new();
    public ParticlePreview Preview = new();

    /// <summary>The most particles one play throws.</summary>
    public int Most(float count = 1)
    {
        int n = 0;
        foreach (var e in Emitters) if (e.Enabled) n += (int)(Math.Max(e.Count.Min, e.Count.Max) * count + .5f);
        return n;
    }
}
