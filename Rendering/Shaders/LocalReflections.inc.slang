//! sampler ReflectionCube filter=Linear address=Clamp
#ifndef CODEX_LOCAL_REFLECTIONS
#define CODEX_LOCAL_REFLECTIONS
// What stands round the eye, for smooth surfaces to mirror where nothing better is known (what the last frame showed there).
// CodexEngine.Rendering.LocalReflections keeps the cube and says how to draw into it.
//
//     float4 around = SurroundingsAt(position, reflection, roughness);
//     color = lerp(whatWasThere, lerp(sky, around.rgb, around.a), ReflectionShare(position));
//
// The cube is seen from one place and mirrored from another, so each texel also holds how far off it is: the ray is run to
// where it meets what the cube saw, and that place looked up. rgb: linear radiance, a: how much of it is not open sky (the
// sky's own light is better worked out than read from a picture).
// The cube takes one pixel sampler: 27, or the one REFLECTION_CUBE_SAMPLER names (as a binding: 16 more) before this file.
#ifndef REFLECTION_CUBE_SAMPLER
#define REFLECTION_CUBE_SAMPLER 43
#endif
[[vk::binding(REFLECTION_CUBE_SAMPLER, 0)]] SamplerCube ReflectionCube;
float4 ReflectionPlace;   // where the cube was seen from; w how much it counts (0: no cube)
float4 ReflectionReach;   // metres from there it counts in full and not at all; the level a surface of roughness 1 reads; the level the distances are read at

// What a pixel drawn into the cube holds: its light, and its distance as something that filters well (0: the open sky).
static const float ReflectionScale = 16;
float4 SurroundingsTexel(float3 radiance, float distance) { return float4(min(radiance, 64), ReflectionScale / (ReflectionScale + distance)); }

float ReflectionShare(float3 position)
{
    return ReflectionPlace.w <= 0 ? 0 : ReflectionPlace.w * saturate((ReflectionReach.y - length(position - ReflectionPlace.xyz)) / (ReflectionReach.y - ReflectionReach.x));
}

// No derivatives are taken, so it may sit in a branch. `r` is a unit vector.
float4 SurroundingsAt(float3 position, float3 r, float roughness)
{
    float3 from = position - ReflectionPlace.xyz, look = r;
    float along = dot(from, r), square = dot(from, from);
    [unroll] for (int i = 0; i < 2; i++)
    {
        // Where the ray leaves a ball as wide as what was seen that way is far.
        float far = ReflectionScale / max(ReflectionCube.SampleLevel(look, ReflectionReach.w).a, .01) - ReflectionScale;
        look = from + r * max(sqrt(max(along * along - square + far * far, 0)) - along, .1);
    }
    float4 seen = ReflectionCube.SampleLevel(look, ReflectionReach.z * roughness * (1.7 - .7 * roughness));
    // (what is a kilometre off or less counts as standing there; a texel half sky holds the sky's light as well)
    return float4(seen.rgb, saturate(seen.a * 40));
}
#endif
