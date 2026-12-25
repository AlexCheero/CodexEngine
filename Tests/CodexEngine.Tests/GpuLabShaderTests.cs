using System.Diagnostics;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>
/// An effect of the tests' own, for what no engine effect shows alone: every kind of parameter read back through a storage buffer,
/// several targets, volumes, cubes, vertex textures, instances, the texture table. Compiled once a run with the engine's shader
/// compiler, which the build of the engine left beside its project.
/// </summary>
static class GpuLabShader
{
    static Effect effect, parts, air;
    static bool tried, partsTried, airTried;

    /// <summary>Null (and a line in the output) where the compiler is not at hand: a copy of the tests away from the repository.</summary>
    public static Effect Effect => Made(ref effect, ref tried, Source);

    /// <summary>What the renderer's parts give a game's effect (BouncedLight, IrradianceProbes ...), as a picture: for those no stock effect reads.</summary>
    public static Effect Parts => Made(ref parts, ref partsTried, PartsSource);

    /// <summary>The passes a game's effect holds for VolumetricLight and VolumetricClouds, with the plainest air and sky.</summary>
    public static Effect Air => Made(ref air, ref airTried, AirSource);

    static Effect Made(ref Effect made, ref bool tried, string source)
    {
        var gpu = GpuLab.Current;
        if (tried) return made;
        tried = true;
        string folder = Path.Combine(Path.GetTempPath(), "codex-gpu-" + Environment.ProcessId);
        try
        {
            if (Compile(folder, source) is { } file) made = new Effect(gpu, File.ReadAllBytes(file));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        if (made == null) GpuLab.Skip("the tests' own effect: Tools/ShaderCompiler is not built beside the engine");
        return made;
    }

    static string Compile(string folder, string text)
    {
        string root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "Tools", "ShaderCompiler", "CompileShaders.targets"))) root = Path.GetDirectoryName(root);
        if (root == null) return null;
        string compiler = new[] { "Release", "Debug" }.Select(c => Path.Combine(root, "Tools", "ShaderCompiler", "bin", c, "net10.0", "CodexEngine.ShaderCompiler.dll"))
            .FirstOrDefault(File.Exists);
        if (compiler == null) return null;
        Directory.CreateDirectory(folder);
        string source = Path.Combine(folder, "Lab.slang");
        File.WriteAllText(source, text);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { compiler, "-o", folder, "-I", Path.Combine(root, "Framework", "Shaders") + ";" + Path.Combine(root, "Rendering", "Shaders"), source }) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        string said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new TestFailure("the tests' effect does not compile: " + said + errors.Result);
        return Path.Combine(folder, "Lab.cfx");
    }

    const string AirSource = """
        #include "Legacy.inc.slang"
        #include "VolumetricLight.inc.slang"
        #include "VolumetricClouds.inc.slang"
        //! technique VolumeLight
        //!   pass P0 vertex=Plain fragment=Gather
        //! technique VolumeAdd
        //!   pass P0 vertex=Plain fragment=Add
        //! technique CloudsSky
        //!   pass P0 vertex=Plain fragment=Clouds
        //! technique CloudsNear
        //!   pass P0 vertex=Plain fragment=CloudsMarked
        //! technique Shade
        //!   pass P0 vertex=Plain fragment=Shade
        //! sampler SurfaceMap filter=Point address=Clamp
        //! sampler VolumeMap filter=Point address=Clamp
        [[vk::binding(16, 0)]] Sampler2D SurfaceMap;
        [[vk::binding(17, 0)]] Sampler2D VolumeMap;
        float3 ViewForward, Eye;
        float4 VolumeParams;
        float2 HalfSize;

        struct Corner { float4 position : POSITION0; float2 uv : TEXCOORD0; };
        struct Pixel { float4 position : SV_Position; float2 uv : TEXCOORD0; };
        Pixel Plain(Corner v) { return { v.position, v.uv }; }

        // A hundredth of white light a metre, the same everywhere.
        struct EvenAir : ILitAir { float Density(float3 p) { return .01; } float3 LightAt(float3 p) { return 1; } };
        float4 Gather(Pixel p) : SV_Target0
        {
            EvenAir air;
            float depth = SurfaceMap.SampleLevel(p.uv, 0).a;
            return GatherAir(air, Eye, ViewForward, min(depth, VolumeParams.y), depth, .5, 0) * float4(VolumeParams.xxx, 1);
        }
        float4 Add(Pixel p) : SV_Target0 { return float4(WidenAir(VolumeMap, SurfaceMap, p.uv, HalfSize), 0); }

        struct EmptySky : ICloudySky { float3 Behind(float3 dir) { return 0; } float3 Hazed(float3 colour, float3 position) { return colour; } };
        float4 March(Pixel p)
        {
            EmptySky sky; CloudLight light; float start;
            light.toSun = float3(0, 1, 0); light.sun = 1; light.under = .2; light.over = .4; light.flash = 0;
            return CloudMarch(sky, light, Eye, normalize(ViewForward + float3(p.uv.x - .5, 0, p.uv.y - .5)), p.position.xy, start);
        }
        float4 Clouds(Pixel p) : SV_Target0 { return March(p); }
        // (nothing but green: which pass was drawn)
        float4 CloudsMarked(Pixel p) : SV_Target0 { return March(p) * float4(0, 1, 0, 1); }
        float4 Shade(Pixel p) : SV_Target0 { return SunThroughClouds(float3(p.uv.x * 20000, 0, p.uv.y * 20000), float3(0, 1, 0)); }
        """;

    const string PartsSource = """
        #define SCATTERED_SKY_SAMPLER 20
        #define PROBE_SAMPLER 21
        #define BOUNCED_LIGHT_SAMPLER 22
        #define REFLECTION_CUBE_SAMPLER 23
        #include "Legacy.inc.slang"
        #include "ScatteredSky.inc.slang"
        #include "IrradianceProbes.inc.slang"
        #include "BouncedLight.inc.slang"
        #include "LocalReflections.inc.slang"
        //! technique Sky
        //!   pass P0 vertex=Plain fragment=SkyPicture
        //! technique Probes
        //!   pass P0 vertex=Plain fragment=ProbePicture
        //! technique Bounced
        //!   pass P0 vertex=Plain fragment=BouncedPicture
        //! technique Reflected
        //!   pass P0 vertex=Plain fragment=ReflectedPicture
        //! technique Cards
        //!   pass P0 vertex=Plain fragment=SkyPicture
        //! technique CardsMerged
        //!   pass P0 vertex=ByDraw fragment=CardPicture

        // As CodexEngine.Rendering.MergedDraws has them.
        struct CardMaterial { int texture; float cutoff; uint maps, numbers; };
        [[vk::binding(3, 0)]] StructuredBuffer<CardMaterial> CardMaterials;
        [[vk::binding(0, 1)]] Sampler2D Table[];
        float DrawBase;

        float3 Place, Facing;
        float4x4 Before;
        float Roughness;

        // The corner's colour is what is asked: a direction, or a place.
        struct Corner { float4 position : POSITION0; float4 colour : COLOR0; float2 uv : TEXCOORD0; };
        struct Pixel { float4 position : SV_Position; float4 colour : COLOR0; float2 uv : TEXCOORD0; };
        Pixel Plain(Corner v) { return { v.position, v.colour, v.uv }; }

        struct CardPixel { float4 position : SV_Position; float2 uv : TEXCOORD0; nointerpolation uint draw : TEXCOORD1; };
        CardPixel ByDraw(Corner v, uint draw : SV_DrawIndex) { return { v.position, v.uv, draw + (uint) DrawBase }; }
        float4 CardPicture(CardPixel p) : SV_Target0
        {
            CardMaterial m = CardMaterials[p.draw];
            float4 c = Table[NonUniformResourceIndex(m.texture)].Sample(p.uv);
            clip(c.a - m.cutoff);
            return c;
        }

        float4 SkyPicture(Pixel p) : SV_Target0 { return float4(ScatteredSkyAt(normalize(Facing)), 1); }
        float4 ProbePicture(Pixel p) : SV_Target0 { return float4(ProbeIrradiance(Place, normalize(Facing)), 1); }
        float4 BouncedPicture(Pixel p) : SV_Target0 { return float4(BouncedAt(Place, Before), 1); }
        float4 ReflectedPicture(Pixel p) : SV_Target0 { return float4(SurroundingsAt(Place, normalize(Facing), Roughness).rgb, ReflectionShare(Place)); }
        """;

    const string Source = """
        //! technique Parameters
        //!   pass P0 compute=WriteParameters
        //! technique Double
        //!   pass P0 compute=Double
        //! technique Reads
        //!   pass P0 compute=Reads
        //! technique Targets
        //!   pass P0 vertex=Plain fragment=FourTargets
        //! technique Volume
        //!   pass P0 vertex=Plain fragment=FromVolume
        //! technique Cube
        //!   pass P0 vertex=Plain fragment=FromCube
        //! technique Moved
        //!   pass P0 vertex=ByVertexTexture fragment=Colour
        //! technique Instances
        //!   pass P0 vertex=ByInstance fragment=Colour
        //! technique Table
        //!   pass P0 vertex=ByDraw fragment=FromTable
        //! technique TwoPasses
        //!   pass Red vertex=Plain fragment=Red
        //!   pass Green vertex=Plain fragment=Green
        //! technique Stored
        //!   pass P0 vertex=Plain fragment=FromStorage
        //! technique Level
        //!   pass P0 vertex=Plain fragment=FromLevel
        //! technique Forced
        //!   pass P0 vertex=Plain fragment=FromForced
        //! sampler Forced filter=Point address=Clamp

        float Single = 3;
        float2 Two;
        float3 Three = float3(1, 2, 3);
        float4 Four;
        int Whole;
        bool Flag;
        float4x4 Square;
        float3x3 Turn;
        float4x4 Squares[3];
        float Singles[3];
        float2 Twos[3];
        float3 Threes[2];
        float4 Fours[2];
        float Level;

        [[vk::binding(1, 0)]] RWStructuredBuffer<float4> Out;
        [[vk::binding(2, 0)]] StructuredBuffer<float4> In;
        [[vk::binding(16, 0)]] Sampler2D Picture;
        [[vk::binding(17, 0)]] Sampler3D Volume;
        [[vk::binding(18, 0)]] SamplerCube Cube;
        [[vk::binding(19, 0)]] Sampler2D Forced;
        [[vk::binding(48, 0)]] Sampler2D Heights;
        [[vk::binding(0, 1)]] Sampler2D Table[];

        [shader("compute")]
        [numthreads(1, 1, 1)]
        void WriteParameters()
        {
            float4 p = float4(1, 2, 3, 1);
            Out[0] = float4(Single, Two, 0);
            Out[1] = float4(Three, 0);
            Out[2] = Four;
            Out[3] = float4(Whole, Flag ? 1 : 0, 0, 0);
            Out[4] = mul(p, Square);
            Out[5] = float4(mul(p.xyz, Turn), 0);
            Out[6] = In[0];
            Out[7] = mul(p, Squares[0]);
            Out[8] = mul(p, Squares[2]);
            Out[9] = float4(Singles[0], Singles[1], Singles[2], 0);
            Out[10] = float4(Twos[0], Twos[2]);
            Out[11] = float4(Threes[1], 0);
            Out[12] = Fours[1];
        }

        [shader("compute")]
        [numthreads(4, 1, 1)]
        void Double(uint3 id : SV_DispatchThreadID) { Out[id.x] = In[id.x] * 2; }

        [shader("compute")]
        [numthreads(1, 1, 1)]
        void Reads() { Out[0] = Picture.SampleLevel(float2(.5, .5), 0); Out[1] = Volume.SampleLevel(float3(.5, .5, .75), 0); }

        struct Corner { float4 position : POSITION0; float4 colour : COLOR0; float2 uv : TEXCOORD0; };
        struct Pixel { float4 position : SV_Position; float4 colour : COLOR0; float2 uv : TEXCOORD0; nointerpolation uint draw : TEXCOORD1; };

        [shader("vertex")]
        Pixel Plain(Corner v) { return { v.position, v.colour, v.uv, 0 }; }

        [shader("vertex")]
        Pixel ByVertexTexture(Corner v)
        {
            Pixel p = { v.position, v.colour, v.uv, 0 };
            p.position.y += Heights.SampleLevel(v.uv, 0).r;
            return p;
        }

        [shader("vertex")]
        Pixel ByInstance(Corner v, float4 place : TEXCOORD1, float4 tint : COLOR1)
        {
            return { float4(v.position.xy * place.zw + place.xy, v.position.zw), tint, v.uv, 0 };
        }

        [shader("vertex")]
        Pixel ByDraw(Corner v, float4 place : TEXCOORD1, float4 tint : COLOR1, uint draw : SV_DrawIndex)
        {
            return { float4(v.position.xy * place.zw + place.xy, v.position.zw), tint, v.uv, draw };
        }

        struct FourColours { float4 a : SV_Target0; float4 b : SV_Target1; float4 c : SV_Target2; float4 d : SV_Target3; };

        [shader("fragment")]
        FourColours FourTargets(Pixel p) { return { float4(1, 0, 0, 1), float4(0, 1, 0, 1), float4(0, 0, 1, 1), float4(p.uv, 1, 1) }; }

        [shader("fragment")] float4 Colour(Pixel p) : SV_Target0 { return p.colour; }
        [shader("fragment")] float4 Red(Pixel p) : SV_Target0 { return float4(1, 0, 0, 1); }
        [shader("fragment")] float4 Green(Pixel p) : SV_Target0 { return float4(0, 1, 0, 1); }
        [shader("fragment")] float4 FromVolume(Pixel p) : SV_Target0 { return Volume.Sample(float3(p.uv, Level)); }
        [shader("fragment")] float4 FromCube(Pixel p) : SV_Target0 { return Cube.Sample(p.colour.xyz * 2 - 1); }
        [shader("fragment")] float4 FromStorage(Pixel p) : SV_Target0 { return In[0]; }
        [shader("fragment")] float4 FromLevel(Pixel p) : SV_Target0 { return Picture.SampleLevel(p.uv, Level); }
        [shader("fragment")] float4 FromForced(Pixel p) : SV_Target0 { return Forced.Sample(p.uv); }
        [shader("fragment")] float4 FromTable(Pixel p) : SV_Target0 { return Table[NonUniformResourceIndex((uint)Fours[0][p.draw])].Sample(p.uv); }
        """;
}
