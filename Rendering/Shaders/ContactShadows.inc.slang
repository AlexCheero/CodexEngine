#ifndef CODEX_CONTACT_SHADOWS
#define CODEX_CONTACT_SHADOWS
// The last few decimetres a shadow map's texels are too wide for (under a kerb, a tyre, a chair's leg): a short trace
// toward the sun through a depth picture, meant for the frame before's, which a forward renderer has while it shades.
//
//     lit *= ContactVisibility(DepthPicture, NumberPicture, ToItsClip, position, normal, SunDirection, eye, reach, SunScatterAt(position));
//
// `depths` holds the eye depth along the view axis in alpha (ScreenSpaceAmbientOcclusion's surface target). `reach`: x the
// trace's length in metres, y the distance from the eye at which it has faded out. `numbers` is the same frame's moving
// objects (ScreenSpaceAmbientOcclusion.Ids, not 0 where one was): they stand elsewhere by now, so they throw nothing, or a
// fast car drags a dark strip behind it. Don't call it for what moves itself: it finds its own last place. `start` (0..1) scatters the
// first step from pixel to pixel, for temporal smoothing to even out.
static const int ContactSteps = 8;
float ContactVisibility(Sampler2D depths, Sampler2D numbers, float4x4 toClip, float3 position, float3 normal, float3 sun, float3 eye, float2 reach, float start)
{
    float3 toEye = eye - position;
    float away = length(toEye), fade = saturate((1 - away / reach.y) * 3), facing = dot(normal, sun);
    [branch] if (fade <= 0 || facing <= .02) return 1;
    // A pixel's depth on a surface seen edge on differs from its neighbour's by this much: nearer is no blocker.
    float slack = .01 + away * .0015 / max(dot(normal, toEye) / away, .02);
    float thick = slack + .12;
    float span = reach.x * max(1, away / 15);
    float4 from = mul(float4(position + normal * .008, 1), toClip), along = mul(float4(sun * span, 0), toClip);
    float shade = 0;
    [loop] for (int i = 0; i < ContactSteps; i++)
    {
        float t = (i + start) / ContactSteps;
        float4 c = from + along * t;
        float2 uv = c.xy / c.w * float2(.5, -.5) + .5;
        if (c.w < .05 || any(uv < 0) || any(uv > 1)) break;
        float behind = c.w - depths.SampleLevel(uv, 0).a;
        if (behind > slack && behind < thick && numbers.SampleLevel(uv, 0).r < .5) { shade = 1 - t * t; break; }
    }
    return 1 - shade * fade;
}
#endif
