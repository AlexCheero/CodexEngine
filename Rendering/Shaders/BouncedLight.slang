#include "Legacy.inc.slang"
//! sampler Scene filter=LinearMipPoint address=Clamp
//! sampler Surfaces filter=Point address=Clamp
//! sampler Small filter=Point address=Clamp
//! sampler Before filter=LinearMipPoint address=Clamp
//! sampler Raw filter=Point address=Clamp
// The light that lit surfaces throw on their neighbours, found in the finished picture (CodexEngine.Rendering.BouncedLight):
// the picture shrunk, a few looks round each pixel for what stands over its surface, and the frames' answers blended. What
// comes out is the mean radiance over the surface's hemisphere, weighed by the cosine, that comes from what is on screen
// (0 where nothing is seen): times the albedo it is the light to add. In alpha the eye depth, to find it by next frame.
[[vk::binding(16, 0)]] Sampler2D Scene;
[[vk::binding(17, 0)]] Sampler2D Surfaces;   // eye depth in alpha (ScreenSpaceAmbientOcclusion)
[[vk::binding(18, 0)]] Sampler2D Small;      // the shrunk picture, its depth in alpha
[[vk::binding(19, 0)]] Sampler2D Before;     // the last frame's answer
[[vk::binding(20, 0)]] Sampler2D Raw;        // this frame's, before it is evened out and blended
float4 Camera;       // one texel of the full picture, inverse perspective scales
float4 Settings;     // reach (m), the brightest a surface counts as, share of the new frame, the frame's turn (0..1)
float2 AnswerTexel;  // one texel of the answer
float4x4 Reproject;  // (ndc*depth, depth, 1) of this frame to the last frame's clip space
static const float Background = 4096;

struct Screen { float4 position : SV_Position; float2 uv : TEXCOORD0; };
Screen Project(float4 position : POSITION0, float2 uv : TEXCOORD0) { Screen v; v.position = position; v.uv = uv; return v; }
float DepthAt(float2 uv) { return Surfaces.SampleLevel(uv, 0).a; }
float3 PlaceOf(float2 uv, float z) { return float3((uv * 2 - 1) * Camera.zw * float2(1, -1), -1) * z; }
// The middle of the full picture's texel under a place, whose depth is read there.
float2 Middle(float2 uv) { return (floor(uv / Camera.xy + .001) + .5) * Camera.xy; }
float3 Shorter(float3 centre, float3 low, float3 high)
{
    float3 a = centre - low, b = high - centre;
    return dot(a, a) < dot(b, b) ? a : b;
}
float3 FacingOf(float2 uv, float3 p)
{
    float2 dx = float2(Camera.x, 0), dy = float2(0, Camera.y);
    float3 x = Shorter(p, PlaceOf(uv - dx, DepthAt(uv - dx)), PlaceOf(uv + dx, DepthAt(uv + dx)));
    float3 y = Shorter(p, PlaceOf(uv - dy, DepthAt(uv - dy)), PlaceOf(uv + dy, DepthAt(uv + dy)));
    float3 n = cross(y, x);
    n *= rsqrt(max(dot(n, n), 1e-18));
    return dot(n, p) > 0 ? -n : n;
}

// A quarter of the picture's width and height: the mean of the texels that lie as deep as the middle one.
float4 ShrinkPS(Screen v) : SV_Target0
{
    float2 uv = Middle(v.uv);
    float depth = DepthAt(uv);
    if (depth >= Background) return float4(0, 0, 0, depth);
    float3 sum = 0; float weights = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        float2 at = uv + (float2(i & 1, i >> 1) * 2 - 1) * Camera.xy;
        float w = saturate(1.5 - abs(DepthAt(at) - depth) / (.05 + depth * .02)) + 1e-3;
        float3 c = max(Scene.SampleLevel(at, 0).rgb, 0);
        // (held down before it is averaged, or one lamp's lens would light a room)
        sum += c * min(1, Settings.y / max(max(c.r, max(c.g, c.b)), 1e-4)) * w;
        weights += w;
    }
    return float4(sum / weights, depth);
}

static const int Ways = 4, Looks = 8;
float4 GatherPS(Screen v) : SV_Target0
{
    float2 uv = Middle(v.uv);
    float depth = DepthAt(uv);
    if (depth >= Background) return float4(0, 0, 0, depth);
    float3 p = PlaceOf(uv, depth), n = FacingOf(uv, p);
    // How far across the picture the reach is, and no farther than this share of its height.
    float2 span = min(Settings.x / (2 * depth) / Camera.w, .65) * float2(Camera.w / Camera.z, 1);
    float2 pixel = floor(v.position.xy);
    float turn = frac(52.9829189 * frac(dot(pixel, float2(.06711056, .00583715))) + Settings.w);
    float start = frac(dot(pixel, float2(.7548777, .5698403)) + Settings.w * 7.13);
    float2 way; sincos(turn * 1.5707963, way.y, way.x);
    float3 light = 0;
    [loop] for (int i = 0; i < Ways; i++)
    {
        float horizon = .03;
        [loop] for (int j = 0; j < Looks; j++)
        {
            float t = (j + start) / Looks;
            float2 at = uv + way * span * (t * t + .004);
            if (any(at < 0) || any(at > 1)) break;
            float4 seen = Small.SampleLevel(at, 0);
            if (seen.a >= Background) continue;
            // (its own place, or the depth of one texel laid over another tilts what is flat)
            float2 its = Middle((floor(at / (Camera.xy * 4)) + .5) * Camera.xy * 4);
            float3 d = PlaceOf(its, seen.a) - p;
            float square = dot(d, d);
            float rise = dot(n, d) * rsqrt(max(square, 1e-6));
            // What rises over all nearer looks that way fills the hemisphere between: its share is the difference of the squared sines.
            float near = saturate(1 - square / (Settings.x * Settings.x));
            if (rise > horizon && near > 0)
            {
                light += seen.rgb * (rise * rise - horizon * horizon) * near;
                horizon = rise;
            }
        }
        way = float2(-way.y, way.x);
    }
    light /= Ways;
    return float4(light, depth);
}

// Evened out along the surface (eight neighbours, as far as they lie in its plane) and blended into the frames before. What those
// remember is held to what the neighbours allow now, or a car would leave its light on the road behind it.
float4 EvenPS(Screen v) : SV_Target0
{
    float4 mine = Raw.SampleLevel(v.uv, 0);
    if (mine.a >= Background) return mine;
    float2 uv = Middle(v.uv);
    float3 p = PlaceOf(uv, mine.a), n = FacingOf(uv, p);
    float3 sum = mine.rgb, squares = mine.rgb * mine.rgb; float weights = 1;
    float slack = .02 + mine.a * .006;
    [unroll] for (int i = 0; i < 8; i++)
    {
        float a = i * .7853982 + Settings.w * 6.2831853;
        float2 at = v.uv + round(float2(cos(a), sin(a)) * ((i & 1) ? 2.2 : 4.4)) * AnswerTexel;
        float4 c = Raw.SampleLevel(at, 0);
        float w = all(at > 0) && all(at < 1) ? saturate(1 - abs(dot(PlaceOf(Middle(at), c.a) - p, n)) / slack) : 0;
        sum += c.rgb * w; squares += c.rgb * c.rgb * w; weights += w;
    }
    float3 mean = sum / weights, spread = sqrt(max(squares / weights - mean * mean, 0));
    float4 old = mul(float4((uv * float2(2, -2) + float2(-1, 1)) * mine.a, mine.a, 1), Reproject);
    float2 there = old.xy / max(old.w, 1e-4) * float2(.5, -.5) + .5;
    [branch] if (Settings.z < 1 && old.w > 0 && all(there > 0) && all(there < 1))
    {
        float4 before = Before.SampleLevel(there, 0);
        float same = saturate(2 - abs(before.a - old.w) / (.05 + old.w * .02));
        mean = lerp(mean, clamp(before.rgb, mean - spread, mean + spread), same * (1 - Settings.z));
    }
    return float4(mean, mine.a);
}
//! technique Shrink
//!   pass P0 vertex=Project fragment=ShrinkPS
//! technique Gather
//!   pass P0 vertex=Project fragment=GatherPS
//! technique Even
//!   pass P0 vertex=Project fragment=EvenPS
