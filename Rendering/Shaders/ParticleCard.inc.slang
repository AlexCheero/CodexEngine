#ifndef CODEX_PARTICLE_CARD
#define CODEX_PARTICLE_CARD
// How a particle of a ParticleSystem is put on the screen: the vertex stage and its cover, for any effect that has
// `float4x4 ViewProjection` and `float3 EyePosition` before this include. The effect adds a pixel stage with its own light
// and fog, and two techniques, which ParticleMaterial names.
float4 ParticleRight;   // the camera's right
float4 ParticleUp;      // and up
float4 ParticleDepth;   // eye depth of a place: dot(xyz, p) + w
// With PARTICLE_TABLE defined before this include as the name of a table the effect declares ([[vk::binding(0, 1)]] Sampler2D Name[];) there
// are also the emitters' textures: ParticlePictured and ParticleGlowPictured in place of the two below. With PARTICLE_TRAILS defined
// there is the vertex stage of trails, ParticleTrailVS, for two techniques more.
float4 ParticleView;    // a pixel's size (m) at 1 m of depth, the pass (ParticleBlend), which looks (0: all, 1: puffs, 2: the rest)
float3 ParticleOrigin;  // where the picture's zero lies in the world (ParticleSystem.RenderOrigin): what is drawn counts from it
float4 ParticlePages[16];   // where in the texture table the library's textures are, by number; -1: nowhere

// One corner (-1..1) of a card, and the particle as Particles.slang's Simulate wrote it.
struct ParticleVertex
{
    float4 corner : POSITION0;
    float4 place : TEXCOORD1;    // where, size (0: none)
    float4 tail : TEXCOORD2;     // the way a streak shows, the phase it turned to
    float4 color : TEXCOORD3;    // sRGB, alpha
    float4 look : TEXCOORD4;     // ParticleLook (+ 8 lying on the ground), aspect, softness, core
    float4 light : TEXCOORD5;    // brightness, tumble, least pixels, ParticleBlend
    float4 page : TEXCOORD6;     // its texture's number (0: none), the picture of the sheet, columns + 64*rows + 4096*(how lit, 0..100), soft (m)
};
struct ParticleLit
{
    float4 clip : SV_Position;
    float4 color : TEXCOORD0;
    float4 shape : TEXCOORD1;    // place on the card (-1..1), softness, core
    float4 at : TEXCOORD2;       // position in the world (from ParticleOrigin), brightness
    float4 kind : TEXCOORD3;     // ParticleLook, eye depth
    nointerpolation float4 page : TEXCOORD4;   // its texture's place in the table (-1: none), the picture, columns, rows
    float4 round : TEXCOORD5;    // from its middle, in its sizes; soft (m)
    nointerpolation float lit : TEXCOORD6;     // 0..1
};

void ParticlePage(ParticleVertex v, inout ParticleLit o)
{
    uint n = (uint)(v.page.x + .5), sheet = (uint)(v.page.z + .5);
    o.page = float4(n > 0 ? ParticlePages[n >> 2][n & 3] : -1, v.page.y, sheet & 63, (sheet >> 6) & 63);
    o.lit = (sheet >> 12) * .01;
}

ParticleLit ParticleVS(ParticleVertex v)
{
    ParticleLit o = (ParticleLit)0;
    o.clip = float4(2, 2, 2, 1);
    float size = v.place.w;
    if (size <= 0 || v.color.a < .004 || abs(v.light.w - ParticleView.y) > .5) return o;
    bool puff = (v.look.x >= 8 ? v.look.x - 8 : v.look.x) < .5;
    if (ParticleView.z > .5 && puff != (ParticleView.z < 1.5)) return o;
    v.place.xyz -= ParticleOrigin;
    float3 p = v.place.xyz;
    float phase = v.tail.w, alpha = 1;
    float least = v.light.z * ParticleView.x * max(dot(ParticleDepth.xyz, p) + ParticleDepth.w, .05);
    if (size < least) { alpha = max(.3, size / least); size = least; }
    bool lying = v.look.x >= 8;
    float kind = lying ? v.look.x - 8 : v.look.x;
    if (kind > 3.5) return o;   // a trail: ParticleTrailVS
    float2 c = v.corner.xy;
    if (kind < .5 && v.page.x > .5)
    {
        // A picture, turned as it spins.
        float s = sin(phase), k = cos(phase);
        p += ((ParticleRight.xyz * k + ParticleUp.xyz * s) * c.x + (ParticleUp.xyz * k - ParticleRight.xyz * s) * (c.y * v.look.y)) * size;
    }
    else if (kind < .5) p += (ParticleRight.xyz * c.x + ParticleUp.xyz * c.y) * size;
    else if (kind < 1.5)
    {
        float3 side = cross(v.tail.xyz, EyePosition - p);
        float across = length(side);
        if (across < 1e-9) return o;
        side /= across;
        // (c.y -1: the tail, narrower)
        p += (c.y < 0 ? -v.tail.xyz : float3(0, 0, 0)) + side * (c.x * size * (c.y < 0 ? .3 : 1));
    }
    else if (kind < 2.5)
    {
        float s = sin(phase), k = cos(phase);
        float3 a, b;
        if (lying) { a = float3(k, 0, s); b = float3(-s, 0, k); p.y += .003; }
        else
        {
            a = ParticleRight.xyz * k + ParticleUp.xyz * s;
            b = (ParticleUp.xyz * k - ParticleRight.xyz * s) * lerp(1, max(.08, abs(cos(phase * .7))), v.light.y);
        }
        p += (a * c.x + b * (c.y * v.look.y)) * size;
    }
    else
    {
        // A bird seen as two triangles: head, left tip, tail, right tip round the card's corners.
        float3 along = float3(v.tail.x, 0, v.tail.z);
        float l = length(along);
        along = l > 1e-5 ? along / l : float3(0, 0, -1);
        float3 side = float3(-along.z, 0, along.x);
        float beat = sin(phase) * .9;
        if (c.x * c.y > 0) p += along * (c.x < 0 ? .35 : -.45) * size;
        else p += (side * ((c.x > 0 ? 1 : -1) * cos(beat)) + float3(0, sin(beat), 0)) * size;
    }
    o.clip = mul(float4(p, 1), ViewProjection);
    o.color = float4(v.color.rgb, v.color.a * alpha);
    o.shape = float4(c, v.look.zw);
    o.at = float4(p, v.light.x);
    o.kind = float4(kind, dot(ParticleDepth.xyz, p) + ParticleDepth.w, 0, 0);
    o.round = float4((p - v.place.xyz) / size, v.page.w);
    ParticlePage(v, o);
    return o;
}

#ifdef PARTICLE_TRAILS
static const uint ParticleWaySlots = 12;
[[vk::binding(9, 0)]] StructuredBuffer<float4> ParticleWays;   // where each particle was, ParticleWaySlots places a particle
// A trail: a strip through those places. The corner's y is how many of them back.
ParticleLit ParticleTrailVS(ParticleVertex v)
{
    ParticleLit o = (ParticleLit)0;
    o.clip = float4(2, 2, 2, 1);
    float size = v.place.w, alpha = 1, kind = v.look.x >= 8 ? v.look.x - 8 : v.look.x;
    if (kind < 3.5 || size <= 0 || v.color.a < .004 || abs(v.light.w - ParticleView.y) > .5) return o;
    uint home = (uint)(v.tail.x + .5) * ParticleWaySlots;
    int passed = (int)v.tail.y, last = (int)ParticleWaySlots - 1, j = (int)(v.corner.y + .5);
    float3 at[3];
    [unroll] for (int i = 0; i < 3; i++)
    {
        int back = clamp(j + i - 1, 0, last), slot = passed - back + 1;
        at[i] = back == 0 ? v.place.xyz : ParticleWays[home + (uint)max(slot, 0) % ParticleWaySlots].xyz;
        // (the end creeps along to the next place, so the trail does not shorten in jumps)
        if (back == last && slot >= 0) at[i] = lerp(at[i], ParticleWays[home + (uint)(slot + 1) % ParticleWaySlots].xyz, frac(v.tail.y));
    }
    [unroll] for (int k = 0; k < 3; k++) at[k] -= ParticleOrigin;
    float3 p = at[1];
    float3 side = cross(at[0] - at[2], EyePosition - p);
    float across = length(side), t = (float)j / last;
    side = across > 1e-9 ? side / across : float3(0, 0, 0);
    size *= lerp(1, v.look.y, t);
    float depth = max(dot(ParticleDepth.xyz, p) + ParticleDepth.w, .05), least = v.light.z * ParticleView.x * depth;
    if (size < least) { alpha = max(.3, size / least); size = least; }
    p += side * (v.corner.x * size);
    o.clip = mul(float4(p, 1), ViewProjection);
    o.color = float4(v.color.rgb, v.color.a * alpha);
    o.shape = float4(v.corner.x, 1 - 2 * t, v.look.zw);
    o.at = float4(p, v.light.x);
    o.kind = float4(1, dot(ParticleDepth.xyz, p) + ParticleDepth.w, 0, 0);   // (its pixels are a streak's)
    o.round = float4(side * v.corner.x, v.page.w);
    ParticlePage(v, o);
    return o;
}
#endif

// How much of the pixel the particle covers.
float ParticleCover(ParticleLit v)
{
    float soft = max(v.shape.z, .002);
    if (v.kind.x < .5) return saturate((1 - length(v.shape.xy)) / soft);
    if (v.kind.x < 1.5) return saturate((1 - abs(v.shape.x)) / soft) * (v.shape.y * .5 + .5);
    return 1;
}

// An additive particle's light, its colour given linear: plain, or round a white-hot middle.
float3 ParticleGlow(ParticleLit v, float3 tint)
{
    float strength = v.color.a * v.at.w;
    if (v.shape.w <= 0) return tint * (ParticleCover(v) * strength);
    float r2 = v.kind.x < .5 ? dot(v.shape.xy, v.shape.xy) : v.shape.x * v.shape.x;
    float rim = saturate(1 - r2); rim *= rim;
    float core = exp2(-r2 * v.shape.w) * rim;
    float along = v.kind.x > .5 && v.kind.x < 1.5 ? v.shape.y * .5 + .5 : 1;
    return (tint * (rim * .5) + lerp(tint, float3(1, 1, 1), .45) * core) * (strength * along);
}

// What is left of a particle before a surface `behind` metres deep (ScreenSpaceAmbientOcclusion.Surfaces, alpha) at its pixel, and
// close to the eye: 1 for one that is not soft.
float ParticleSoft(ParticleLit v, float behind)
{
    return v.round.w > 0 ? saturate((behind - v.kind.y) / v.round.w) * saturate(v.kind.y / v.round.w) : 1;
}

// Toward where a particle faces at the pixel, as a ball, for lighting it.
float3 ParticleFacing(ParticleLit v, float3 toEye)
{
    float r2 = saturate(dot(v.round.xyz, v.round.xyz));
    return normalize(v.round.xyz * .8 + toEye * (sqrt(1 - r2) + .25));
}

#ifdef PARTICLE_TABLE
float4 ParticleSheet(ParticleLit v, float2 uv, float number, float2 across, float2 down)
{
    uint columns = max((uint)v.page.z, 1u), rows = max((uint)v.page.w, 1u), n = (uint)number % (columns * rows);
    uint place = (uint)(v.page.x + .5);
    float2 size, cell = 1.0 / float2(columns, rows);
    PARTICLE_TABLE[NonUniformResourceIndex(place)].GetDimensions(size.x, size.y);
    // (half a texel in, so the picture beside it does not show)
    float2 rim = .5 / (size * cell);
    return PARTICLE_TABLE[NonUniformResourceIndex(place)].SampleGrad((float2(n % columns, n / columns) + clamp(uv, rim, 1 - rim)) * cell, across * cell, down * cell);
}
// The particle's colour (display-encoded) and how much of the pixel it covers, by its texture or else by its shape.
float4 ParticlePictured(ParticleLit v)
{
    float2 uv = float2(v.shape.x, -v.shape.y) * .5 + .5, across = ddx(uv), down = ddy(uv);
    if (v.page.x < 0) return float4(v.color.rgb, v.color.a * ParticleCover(v));
    float4 c = ParticleSheet(v, uv, floor(v.page.y), across, down);
    float next = frac(v.page.y);
    if (next > .004) c = lerp(c, ParticleSheet(v, uv, floor(v.page.y) + 1, across, down), next);
    return c * v.color;
}
// ParticleGlow with the texture's picture in place of the shape; `picture`: ParticlePictured.
float3 ParticleGlowPictured(ParticleLit v, float4 picture, float3 tint)
{
    if (v.page.x < 0) return ParticleGlow(v, tint);
    return tint * (picture.a * v.at.w);
}
#endif
#endif
