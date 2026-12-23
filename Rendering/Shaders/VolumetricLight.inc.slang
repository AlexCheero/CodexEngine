#ifndef CODEX_VOLUMETRIC_LIGHT
#define CODEX_VOLUMETRIC_LIGHT
// Light scattered by the air: sun shafts between buildings, the glow round lamps and beams. Gathered along the view ray at half
// the scene's size, then widened by depth and added. CodexEngine.Rendering.VolumetricLight runs the two passes; the
// game's effect holds them, as only it knows its lights and its haze:
//
//     struct CityAir : ILitAir { ... }
//     float4 GatherPS(...) : SV_Target0 { return GatherAir(air, eye, direction, reach, depth, start, thickest); }
//     float4 AddPS(...)    : SV_Target0 { return float4(WidenAir(HalfSizeMap, SurfaceMap, uv, halfSize) * Exposure, 0); }
//
// For the sun in the air use SunInAir (DirectionalShadows.inc.slang) times AirPhase; for lamps the loop of LocalLights.inc.slang.
interface ILitAir
{
    // How much of the light a metre of the air at p scatters.
    float Density(float3 p);
    // The light that reaches p and is scattered toward the eye.
    float3 LightAt(float3 p);
}

// How much light turned by an angle of cosine mu goes on that way: g 0 evenly, toward 1 mostly forward (Henyey and Greenstein).
float AirPhase(float mu, float g) { float g2 = g * g; return (1 - g2) / (12.566371 * pow(max(1 + g2 - 2 * g * mu, 1e-3), 1.5)); }

static const int AirSteps = 12;
// From the eye along the unit vector dir over `reach` metres. `start` (0..1) scatters the steps from pixel to pixel and frame to
// frame for temporal smoothing to even out; `thickest` is the density by which light is lost on its way to the eye.
// `depth` goes into alpha for WidenAir.
float4 GatherAir<A : ILitAir>(A air, float3 eye, float3 dir, float reach, float depth, float start, float thickest)
{
    float stride = reach / AirSteps;
    float3 gathered = 0;
    [loop] for (int i = 0; i < AirSteps; i++)
    {
        float t = (i + start) * stride;
        float3 q = eye + dir * t;
        gathered += air.LightAt(q) * (air.Density(q) * stride * exp(-thickest * t));
    }
    return float4(gathered, depth);
}

// Widened to the full size by the four half-size texels round the pixel, each weighed by how near its depth is to the
// pixel's own: a plain bilinear widening gives the far haze beside a near figure the near haze's little light, a dark fringe.
float3 WidenAir(Sampler2D narrow, Sampler2D depths, float2 uv, float2 halfSize)
{
    float depth = depths.SampleLevel(uv, 0).a;
    float2 at = uv * halfSize - .5, base = floor(at), f = at - base;
    float3 sum = 0; float weight = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 o = float2(k & 1, k >> 1);
        float4 s = narrow.SampleLevel((base + o + .5) / halfSize, 0);
        float w = (o.x > 0 ? f.x : 1 - f.x) * (o.y > 0 ? f.y : 1 - f.y) + 1e-3;
        w /= 1e-2 + abs(s.a - depth) / max(depth, 1);
        sum += s.rgb * w; weight += w;
    }
    return sum / weight;
}
#endif
