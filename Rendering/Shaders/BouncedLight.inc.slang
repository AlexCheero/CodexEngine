//! sampler BouncedMap filter=Point address=Clamp
#ifndef CODEX_BOUNCED_LIGHT
#define CODEX_BOUNCED_LIGHT
// The light the surroundings on screen throw on a surface, as the last frame found it (CodexEngine.Rendering.BouncedLight binds
// it; BouncedLight.slang makes it):
//
//     color += albedo * BouncedAt(position, PreviousViewProjection) * occlusion;
//
// `toItsClip` is that frame's view and projection, unjittered. 0 where that frame did not show the place. No derivatives.
// It takes one pixel sampler: 28, or the one BOUNCED_LIGHT_SAMPLER names (as a binding: 16 more) before this file.
#ifndef BOUNCED_LIGHT_SAMPLER
#define BOUNCED_LIGHT_SAMPLER 44
#endif
[[vk::binding(BOUNCED_LIGHT_SAMPLER, 0)]] Sampler2D BouncedMap;
float4 BouncedSize;   // its texel, its width and height
float2 BouncedShare;  // how much of it to add (0: none is bound), the distance at which it has faded out

float3 BouncedAt(float3 position, float4x4 toItsClip)
{
    float4 c = mul(float4(position, 1), toItsClip);
    [branch] if (BouncedShare.x <= 0 || c.w <= .05 || c.w >= BouncedShare.y) return 0;
    float2 uv = c.xy / c.w * float2(.5, -.5) + .5;
    // (toward the picture's edge it goes out gently: past it nothing is known)
    float edge = saturate(min(min(uv.x, uv.y), min(1 - uv.x, 1 - uv.y)) * 16);
    [branch] if (edge <= 0) return 0;
    float2 at = uv * BouncedSize.zw - .5, home = floor(at), f = at - home;
    float4 sum = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        float2 o = float2(i & 1, i >> 1), w = lerp(1 - f, f, o);
        float4 t = BouncedMap.SampleLevel((home + o + .5) * BouncedSize.xy, 0);
        // Only from the surface that is lit, not from what stands before or behind it there.
        sum += float4(t.rgb, 1) * (w.x * w.y * saturate(2 - abs(t.a - c.w) / (.05 + c.w * .02)));
    }
    return sum.rgb / max(sum.a, .05) * (BouncedShare.x * edge * saturate((1 - c.w / BouncedShare.y) * 3));
}
#endif
