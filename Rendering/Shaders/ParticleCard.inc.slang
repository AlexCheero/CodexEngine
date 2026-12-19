#ifndef CODEX_PARTICLE_CARD
#define CODEX_PARTICLE_CARD
// How a particle of a ParticleSystem is put on the screen: the vertex stage and its cover, for any effect that has
// `float4x4 ViewProjection` and `float3 EyePosition` before this include. The effect adds a pixel stage with its own light
// and fog, and two techniques, which ParticleMaterial names.
float4 ParticleRight;   // the camera's right
float4 ParticleUp;      // and up
float4 ParticleDepth;   // eye depth of a place: dot(xyz, p) + w
float4 ParticleView;    // a pixel's size (m) at 1 m of depth, the pass (ParticleBlend), which looks (0: all, 1: puffs, 2: the rest)

// One corner (-1..1) of a card, and the particle as Particles.slang's Simulate wrote it.
struct ParticleVertex
{
    float4 corner : POSITION0;
    float4 place : TEXCOORD1;    // where, size (0: none)
    float4 tail : TEXCOORD2;     // the way a streak shows, the phase it turned to
    float4 color : TEXCOORD3;    // sRGB, alpha
    float4 look : TEXCOORD4;     // ParticleLook (+ 8 lying on the ground), aspect, softness, core
    float4 light : TEXCOORD5;    // brightness, tumble, least pixels, ParticleBlend
};
struct ParticleLit
{
    float4 clip : SV_Position;
    float4 color : TEXCOORD0;
    float4 shape : TEXCOORD1;    // place on the card (-1..1), softness, core
    float4 at : TEXCOORD2;       // world position, brightness
    float4 kind : TEXCOORD3;     // ParticleLook
};

ParticleLit ParticleVS(ParticleVertex v)
{
    ParticleLit o = (ParticleLit)0;
    o.clip = float4(2, 2, 2, 1);
    float size = v.place.w;
    if (size <= 0 || v.color.a < .004 || abs(v.light.w - ParticleView.y) > .5) return o;
    bool puff = (v.look.x >= 8 ? v.look.x - 8 : v.look.x) < .5;
    if (ParticleView.z > .5 && puff != (ParticleView.z < 1.5)) return o;
    float3 p = v.place.xyz;
    float phase = v.tail.w, alpha = 1;
    float least = v.light.z * ParticleView.x * max(dot(ParticleDepth.xyz, p) + ParticleDepth.w, .05);
    if (size < least) { alpha = max(.3, size / least); size = least; }
    bool lying = v.look.x >= 8;
    float kind = lying ? v.look.x - 8 : v.look.x;
    float2 c = v.corner.xy;
    if (kind < .5) p += (ParticleRight.xyz * c.x + ParticleUp.xyz * c.y) * size;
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
    o.kind = float4(kind, 0, 0, 0);
    return o;
}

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
#endif
