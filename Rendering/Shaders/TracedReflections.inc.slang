#ifndef CODEX_TRACED_REFLECTIONS
#define CODEX_TRACED_REFLECTIONS
// What a smooth surface mirrors: what the last frame showed there, else what stands round the eye, else the game's own sky.
// A forward renderer's screen-space reflections: no buffer of normals and roughness, the surface being shaded knows its own.
//
//     float4 seen = TraceReflection(Picture, Depths, ToItsClip, position + normal * .08, reflection, trace);
//
// `picture` is the last frame's linear radiance (TemporalAntialiasing.Resolve's answer), `depths` its eye depth along the view
// axis in alpha (ScreenSpaceAmbientOcclusion.Surfaces), `toItsClip` its view and projection, unjittered. `trace`: x the first
// step in metres (0: nothing to trace), y each step's growth, z how thick a surface counts as a share of the step, w the share of the
// screen over which it goes out toward the edge; (.4, 1.55, .2, .12) reaches about 50 m. rgb: the radiance, a: how
// much it counts (0 where the ray leaves the screen or passes behind something). No derivatives.
#include "LocalReflections.inc.slang"

static const int ReflectionSteps = 11, ReflectionHalvings = 4;
float4 TraceReflection(Sampler2D picture, Sampler2D depths, float4x4 toItsClip, float3 p, float3 r, float4 trace)
{
    float t = trace.x, prev = 0;
    float4 result = 0;
    [loop] for (int i = 0; i < ReflectionSteps; i++)
    {
        float4 c = mul(float4(p + r * t, 1), toItsClip);
        if (c.w <= .05) break;
        float2 uv = c.xy / c.w * float2(.5, -.5) + .5;
        if (any(uv < 0) || any(uv > 1)) break;
        float behind = c.w - depths.SampleLevel(uv, 0).a;
        if (behind > 0)
        {
            if (behind < max(.35, (t - prev) * trace.z + c.w * .01))
            {
                // Halved down to the surface between the last step in front of it and this one.
                float lo = prev, hi = t;
                [unroll] for (int b = 0; b < ReflectionHalvings; b++)
                {
                    float mid = (lo + hi) * .5;
                    float4 cm = mul(float4(p + r * mid, 1), toItsClip);
                    float2 um = cm.xy / cm.w * float2(.5, -.5) + .5;
                    if (cm.w > depths.SampleLevel(um, 0).a) hi = mid; else lo = mid;
                }
                float4 ch = mul(float4(p + r * hi, 1), toItsClip);
                float2 uh = ch.xy / ch.w * float2(.5, -.5) + .5;
                float2 e = saturate(min(uh, 1 - uh) / trace.w);
                result = float4(picture.SampleLevel(uh, 0).rgb, e.x * e.y * saturate(2 - hi / 60));
            }
            break;
        }
        prev = t;
        t *= trace.y;
    }
    return result;
}

// What the game knows of its world where neither the last frame nor the cube shows anything.
interface IReflectedWorld
{
    // The open sky along r, blurred for the roughness.
    float3 SkyAlong(float3 r, float roughness);
    // What stands in the way past the cube's reach: rgb its light, a how surely it does (0: open sky).
    float4 FarOff(float3 position, float3 r);
}
// All of it together, at `position` with `normal`, along the unit vector r.
float3 ReflectedLight<W : IReflectedWorld>(W world, Sampler2D picture, Sampler2D depths, float4x4 toItsClip, float4 trace,
    float3 position, float3 normal, float3 r, float roughness)
{
    float3 open = world.SkyAlong(r, roughness), c = open;
    float round = ReflectionShare(position) * saturate((.65 - roughness) * 6);
    [branch] if (round < 1)
    {
        float4 far = world.FarOff(position + normal * .2, r);
        c = lerp(c, far.rgb, far.a);
    }
    [branch] if (round > 0)
    {
        float4 around = SurroundingsAt(position, r, roughness);
        c = lerp(c, lerp(open, around.rgb, around.a), round);
    }
    // (a rough surface's blur is wider than one ray can stand for; a ray toward the eye finds only backs)
    float sharp = saturate((.32 - roughness) * 6);
    [branch] if (trace.x > 0 && sharp > 0 && r.y > -.3)
    {
        float4 seen = TraceReflection(picture, depths, toItsClip, position + normal * .08, r, trace);
        c = lerp(c, seen.rgb, seen.a * sharp);
    }
    return c;
}
#endif
