// The particles of a ParticleSystem, kept and moved on the GPU. Emit makes the frame's new ones from the spawns the CPU
// asked for, one thread a particle; Simulate moves every live one and writes it as an instance of the cards the draws take.
// ParticleSimulation.cs is the same on the CPU: change both.
// The live ones are a run of a ring (the CPU knows when a run has died), so they keep their order from frame to frame.
// Alpha and Additive draw them plainly, unlit and for a display target (the editor's view); a game has its own pixel
// stages over ParticleCard.inc.slang.
//! technique Emit
//!   pass P0 compute=EmitParticles
//! technique Simulate
//!   pass P0 compute=SimulateParticles
//! technique Alpha
//!   pass P0 vertex=ParticleVS fragment=AlphaPS
//! technique Additive
//!   pass P0 vertex=ParticleVS fragment=AdditivePS
//! technique AlphaPages
//!   pass P0 vertex=ParticleVS fragment=AlphaPagesPS
//! technique AdditivePages
//!   pass P0 vertex=ParticleVS fragment=AdditivePagesPS
//! technique AlphaTrail
//!   pass P0 vertex=ParticleTrailVS fragment=AlphaPS
//! technique AdditiveTrail
//!   pass P0 vertex=ParticleTrailVS fragment=AdditivePS
//! technique AlphaTrailPages
//!   pass P0 vertex=ParticleTrailVS fragment=AlphaPagesPS
//! technique AdditiveTrailPages
//!   pass P0 vertex=ParticleTrailVS fragment=AdditivePagesPS
//! technique SortKeys
//!   pass P0 compute=SortKeys
//! technique SortNear
//!   pass P0 compute=SortNear
//! technique SortFar
//!   pass P0 compute=SortFar
//! technique SortGather
//!   pass P0 compute=SortGather

#include "ColorSpace.inc.slang"
[[vk::binding(0, 1)]] Sampler2D ParticleTextures[];
#define PARTICLE_TABLE ParticleTextures
#define PARTICLE_TRAILS
float4x4 ViewProjection;
float3 EyePosition;
#include "ParticleCard.inc.slang"
#include "ViewRays.inc.slang"

// ParticleLibrary.Row
struct Emitter
{
    float4 shape;      // ParticleShape, surface only, upper half, the direction's spread
    float4 extent;     // half size, the velocity kept
    float4 offset;     // the middle, a streak's seconds
    float4 speed;      // along the direction, any way
    float4 rise;       // up, outward
    float4 life;       // life, size
    float4 growth;     // growth a second, delay, duration
    float4 forces;     // drag, gravity, turbulence, eddy size
    float4 ground;     // meets it, bounce, friction, life after it
    float4 spin;       // spin, sway, bounces
    float4 look;       // ParticleLook, aspect, softness, core
    float4 light;      // brightness, tumble, least pixels, ParticleBlend
    float4 fade;       // in, out, twinkle
    float4 colorA;
    float4 colorB;
    float4 sizes[4];   // 16 samples over the life
    float4 colors[16];
    float4 sheet;      // texture (0: none), columns + 64*rows, ParticleFrames, pictures a second
    float4 more;       // blends pictures, soft, lit, born turned any way
    float4 meets;      // the scene
};
// ParticleSystem.Spawn
struct Spawn
{
    float4 place;      // where, the ground's height
    float4 direction;  // its way, the turn about y
    float4 velocity;   // of what plays it, seconds its particles are spread over
    float4 extent;     // the shape's stretch, the size's factor
    float4 tint;
    float4 factors;    // life, speed
    uint4 run;         // its first particle among the frame's new ones, how many, emitter, seed
};
struct Particle
{
    float4 place;      // where, age (below 0: not born yet)
    float4 velocity;   // m/s, life
    float4 body;       // size at birth, growth, ground height, phase
    float4 state;      // spin, where between the two colours, bounces made (100: lies still), emitter
    float4 tint;
};
// A draw's instance (ParticleVertex after its corner).
struct Card
{
    float4 place;
    float4 tail;
    float4 color;
    float4 look;
    float4 light;
    float4 page;
};

[[vk::binding(5, 0)]] RWStructuredBuffer<Particle> Particles;
[[vk::binding(6, 0)]] StructuredBuffer<Emitter> Emitters;
[[vk::binding(7, 0)]] StructuredBuffer<Spawn> Spawns;
[[vk::binding(8, 0)]] RWStructuredBuffer<Card> Cards;
[[vk::binding(13, 0)]] RWStructuredBuffer<float4> Ways;   // ParticleWays, being written; only when an emitter leaves trails

float4 ParticleRun;    // the run's first particle in the ring, how many, the ring's size, spawns
float4 ParticleTime;   // the step (s), seconds (wrapped)
//! sampler MetDepths filter=Point address=Clamp
[[vk::binding(16, 0)]] Sampler2D MetDepths;   // the last picture's eye depth in alpha
float4x4 MetClip;      // from the world to that picture
float4 MetEye;         // its eye, 1 when there is one
float4 MetPlanes[4];   // the game's planes: outward, and where: dot(xyz, p) + w is the height over it
float MetPlaneCount;

uint Pcg(uint v)
{
    uint s = v * 747796405u + 2891336453u;
    uint w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
    return (w >> 22u) ^ w;
}
float Next(inout uint r) { r = Pcg(r); return float(r >> 8) * (1.0 / 16777216); }
float Between(inout uint r, float2 ends) { return lerp(ends.x, ends.y, Next(r)); }
float3 Unit(inout uint r)
{
    float y = Next(r) * 2 - 1, a = Next(r) * 6.2831853, k = sqrt(max(0, 1 - y * y));
    return float3(k * cos(a), y, k * sin(a));
}

[shader("compute")]
[numthreads(64, 1, 1)]
void EmitParticles(uint3 id : SV_DispatchThreadID)
{
    uint n = id.x;
    if (n >= (uint)ParticleRun.y) return;
    // The spawn this one belongs to: the last whose run begins at or before it.
    uint lo = 0, hi = (uint)ParticleRun.w - 1;
    while (lo < hi)
    {
        uint mid = (lo + hi + 1) / 2;
        if (Spawns[mid].run.x <= n) lo = mid; else hi = mid - 1;
    }
    Spawn s = Spawns[lo];
    Emitter e = Emitters[s.run.z];
    uint r = Pcg(s.run.w + (n - s.run.x) * 0x9E3779B9u);

    // Where in the shape.
    float3 reach = e.extent.xyz * s.extent.xyz, at = float3(0, 0, 0);
    int shape = (int)(e.shape.x + .5);
    float3 away = Unit(r);
    if (shape == 1)
    {
        if (e.shape.z > .5) away.y = abs(away.y);
        at = away * (e.shape.y > .5 ? 1 : pow(Next(r), 1.0 / 3)) * reach;
    }
    else if (shape == 2)
    {
        at.x = Next(r) * 2 - 1; at.y = Next(r) * 2 - 1; at.z = Next(r) * 2 - 1;
        if (dot(at, at) > 1e-6) away = normalize(at);
        at *= reach;
    }
    else if (shape >= 3)
    {
        float a = Next(r) * 6.2831853;
        away = float3(cos(a), 0, sin(a));
        at = away * (shape == 4 ? 1 : sqrt(Next(r))) * reach;
    }
    float turnS = sin(s.direction.w), turnC = cos(s.direction.w);
    at += e.offset.xyz;
    at = float3(at.x * turnC + at.z * turnS, at.y, at.z * turnC - at.x * turnS);
    away = float3(away.x * turnC + away.z * turnS, away.y, away.z * turnC - away.x * turnS);

    float3 way = s.direction.xyz + Unit(r) * e.shape.w;
    float longSquared = dot(way, way);
    way = longSquared > 1e-8 ? way / sqrt(longSquared) : float3(0, 1, 0);
    float3 v = way * Between(r, e.speed.xy);
    v += Unit(r) * Between(r, e.speed.zw);
    v += away * Between(r, e.rise.zw);
    v.y += Between(r, e.rise.xy);

    Particle p;
    p.velocity.xyz = v * s.factors.y + s.velocity.xyz * e.extent.w;
    p.velocity.w = max(.001, Between(r, e.life.xy) * s.factors.x);
    // Not born yet: a delay, its turn in a spread burst, its moment within a streamed frame.
    float wait = e.growth.z + e.growth.w * Next(r);
    wait += s.velocity.w * Next(r);
    p.place = float4(s.place.xyz + at, -wait);
    p.body.x = Between(r, e.life.zw) * s.extent.w;
    p.body.y = Between(r, e.growth.xy) * s.extent.w;
    p.body.z = s.place.w;
    p.body.w = Next(r) * 6.2831853 * (e.more.w > .5 ? 1 : 0);
    p.state.x = Between(r, e.spin.xy);
    p.state.y = Next(r);
    p.state.z = 0;
    p.state.w = float(s.run.z);
    p.tint = s.tint;
    Particles[((uint)ParticleRun.x + n) % (uint)ParticleRun.z] = p;
}

// Eddies: a smooth flow of the air that changes with the place and the time.
float3 Eddies(float3 q)
{
    return float3(sin(q.y * 1.9 + .4) + cos(q.z * 1.3 + 1.7), sin(q.z * 1.7 + .6) + cos(q.x * 1.4 + 2.1), sin(q.x * 1.6 + 1.1) + cos(q.y * 1.2 + .3)) * .5;
}

// Meets a surface: put back onto it by `deep`, and sent off again or, on one level enough, left lying (true).
bool Meet(inout Particle p, inout float3 v, inout float life, Emitter e, float3 outward, float deep, float age)
{
    p.place.xyz += outward * deep;
    float into = -dot(v, outward);
    if (into <= 0) return false;
    if (e.ground.w >= 0) life = min(life, age + e.ground.w);
    bool bounces = p.state.z < e.spin.w && into > .5;
    if (!bounces && outward.y > .5) { p.state.z = 100; v = float3(0, 0, 0); return true; }
    if (bounces) { p.state.z += 1; p.state.x *= .5; }
    v = (v + outward * into) * (bounces ? e.ground.z : 1) + outward * (bounces ? into * e.ground.y : 0);
    return false;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void SimulateParticles(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)ParticleRun.y) return;
    uint i = ((uint)ParticleRun.x + id.x) % (uint)ParticleRun.z;
    Card card = (Card)0;
    Particle p = Particles[i];
    float age = p.place.w + ParticleTime.x, life = p.velocity.w;
    // (one born within this step moves for the part of it since)
    float dt = clamp(age, 0, ParticleTime.x);
    p.place.w = age;
    if (age < 0 || age >= life) { Particles[i] = p; Cards[i] = card; return; }
    Emitter e = Emitters[(uint)(p.state.w + .5)];

    float3 was = p.place.xyz;
    if (p.state.z < 100 && dt > 0)
    {
        float3 v = p.velocity.xyz;
        v.y -= e.forces.y * dt;
        if (e.forces.z > 0) v += Eddies(p.place.xyz / e.forces.w + ParticleTime.y * .35) * (e.forces.z * dt);
        v *= exp(-e.forces.x * dt);
        p.body.w += p.state.x * dt;
        float sway = e.spin.z * sin(p.body.w * .5);
        p.place.xyz += (v + float3(cos(p.body.w * .23), 0, sin(p.body.w * .23)) * sway) * dt;
        if (e.ground.x > .5 && p.place.y <= p.body.z && v.y <= 0)
        {
            p.place.y = p.body.z;
            if (e.ground.w >= 0) life = min(life, age + e.ground.w);
            if (p.state.z < e.spin.w && -v.y > .5)
            {
                p.state.z += 1; p.state.x *= .5;
                v = float3(v.x * e.ground.z, -v.y * e.ground.y, v.z * e.ground.z);
            }
            else { p.state.z = 100; v = float3(0, 0, 0); }
        }
        if (e.meets.x > .5 && p.state.z < 100)
        {
            bool lies = false;
            for (int k = 0; k < (int)MetPlaneCount && !lies; k++)
            {
                float over = dot(MetPlanes[k].xyz, p.place.xyz) + MetPlanes[k].w;
                if (over < 0) lies = Meet(p, v, life, e, MetPlanes[k].xyz, -over, age);
            }
            if (!lies && MetEye.w > 0)
            {
                float4 clip = mul(float4(p.place.xyz, 1), MetClip);
                float2 uv = float2(clip.x, -clip.y) / max(clip.w, 1e-4) * .5 + .5;
                if (clip.w > .05 && all(abs(uv - .5) < .5))
                {
                    int2 pixel = min((int2)(uv * RayScreen.zw), (int2)RayScreen.zw - 1);
                    float seen = MetDepths.Load(int3(pixel, 0)).a, behind = clip.w - seen;
                    // Only just behind it: what is farther back flies past behind the thing.
                    if (behind > 0 && seen < NoSurfaceDepth && behind < max(.3, length(v) * dt * 1.5))
                    {
                        float3 there = FromEye((pixel + .5) * RayScreen.xy, seen), outward = FacingAt(MetDepths, pixel, there, seen);
                        Meet(p, v, life, e, outward, max(0, dot(there + MetEye.xyz - p.place.xyz, outward)), age);
                    }
                }
            }
        }
        p.velocity = float4(v, life);
    }
    Particles[i] = p;
    if (age >= life) { Cards[i] = card; return; }
    float each = max(e.offset.w, .01) / (ParticleWaySlots - 2);
    bool trail = e.look.x > 3.5;
    if (trail && (dt > 0 || age <= 0))
    {
        // The places passed since the last step, one every `each` seconds of its life. (.01: rather one again than one never)
        float before = age - dt;
        int last = (int)(age / each), first = before <= 0 ? 0 : (int)floor(before / each - .01) + 1;
        for (int k = max(first, last - (int)ParticleWaySlots + 1); k <= last; k++)
            Ways[i * ParticleWaySlots + (uint)k % ParticleWaySlots] = float4(lerp(was, p.place.xyz, saturate((k * each - before) / max(dt, 1e-6))), 1);
    }

    float t = saturate(age / life);
    float at = t * 15;
    uint k = min((uint)at, 14u);
    float part = at - k;
    float grown = lerp(e.sizes[k / 4][k % 4], e.sizes[(k + 1) / 4][(k + 1) % 4], part);
    float4 color = lerp(e.colorA, e.colorB, p.state.y) * lerp(e.colors[k], e.colors[k + 1], part) * p.tint;
    if (e.fade.x > 0) color.a *= saturate(age / e.fade.x);
    if (e.fade.y > 0) color.a *= saturate((life - age) / e.fade.y);
    if (e.fade.z > .5) color.a *= max(0, sin(p.body.w));
    bool lying = p.state.z >= 100;
    card.place = float4(p.place.xyz, max(0, p.body.x * grown + p.body.y * age));
    card.tail = float4(lying ? float3(0, .002, 0) : p.velocity.xyz * e.offset.w, p.body.w);
    if (trail) card.tail.xyz = float3(i, age / each, 0);
    card.color = saturate(color);
    card.look = float4(e.look.x + (lying ? 8 : 0), e.look.yzw);
    card.light = e.light;
    if (e.sheet.x > .5)
    {
        uint sheet = (uint)(e.sheet.y + .5);
        float pictures = float((sheet & 63) * (sheet >> 6)), any = frac(p.state.y * 61.7);
        float picture = e.sheet.z < .5 ? min(t * pictures, pictures - 1) : e.sheet.z < 1.5 ? any * pictures + age * e.sheet.w : floor(any * pictures);
        card.page.y = e.more.x > .5 && e.sheet.z < 1.5 ? picture : floor(picture);
    }
    card.page.x = e.sheet.x;
    card.page.z = e.sheet.y + 4096 * round(saturate(e.more.z) * 100);
    card.page.w = e.more.y;
    Cards[i] = card;
}

// The alpha ones from the back to the front, for a view: SortKeys gives every place its depth, SortNear and SortFar are the
// steps of a bitonic sort (runs of SortRun in one group's memory, longer ones place by place), SortGather writes the cards out in order. Equal
// depths go by age, so nothing swaps to and fro.
static const uint SortRun = 256;
struct SortKey { float depth; uint at; };
[[vk::binding(10, 0)]] RWStructuredBuffer<SortKey> Keys;
[[vk::binding(11, 0)]] RWStructuredBuffer<Card> Sorted;
float4 ParticleSort;   // the held being merged, 1 for its first step, keys
groupshared SortKey held[SortRun];

bool Later(SortKey a, SortKey b) { return a.depth < b.depth || (a.depth == b.depth && a.at > b.at); }   // a is to be drawn after b

[shader("compute")]
[numthreads(64, 1, 1)]
void SortKeys(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)ParticleSort.z) return;
    SortKey k;
    k.depth = -1e30; k.at = id.x;
    if (id.x < (uint)ParticleRun.y)
    {
        Card c = Cards[((uint)ParticleRun.x + id.x) % (uint)ParticleRun.z];
        if (c.place.w > 0 && c.light.w < .5) k.depth = dot(ParticleDepth.xyz, c.place.xyz) + ParticleDepth.w;
    }
    Keys[id.x] = k;
}
void NearStep(uint pair, uint size, bool first)
{
    uint part = size / 2, home = pair / part * size, within = pair % part;
    uint a = home + within, b = first ? home + size - 1 - within : a + part;
    SortKey x = held[a], y = held[b];
    if (Later(x, y)) { held[a] = y; held[b] = x; }
}
[shader("compute")]
[numthreads(128, 1, 1)]
void SortNear(uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    uint home = group.x * SortRun;
    if (home >= (uint)ParticleSort.z) return;
    held[index] = Keys[home + index]; held[index + 128] = Keys[home + index + 128];
    GroupMemoryBarrierWithGroupSync();
    if (ParticleSort.y > .5)
        for (uint size = 2; size <= SortRun; size *= 2)
        {
            NearStep(index, size, true);
            GroupMemoryBarrierWithGroupSync();
            for (uint less = size / 2; less > 1; less /= 2) { NearStep(index, less, false); GroupMemoryBarrierWithGroupSync(); }
        }
    else for (uint less = SortRun; less > 1; less /= 2) { NearStep(index, less, false); GroupMemoryBarrierWithGroupSync(); }
    Keys[home + index] = held[index]; Keys[home + index + 128] = held[index + 128];
}
[shader("compute")]
[numthreads(64, 1, 1)]
void SortFar(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)ParticleSort.z / 2) return;
    uint size = (uint)ParticleSort.x, part = size / 2, home = id.x / part * size, within = id.x % part;
    uint a = home + within, b = ParticleSort.y > .5 ? home + size - 1 - within : a + part;
    SortKey x = Keys[a], y = Keys[b];
    if (Later(x, y)) { Keys[a] = y; Keys[b] = x; }
}
[shader("compute")]
[numthreads(64, 1, 1)]
void SortGather(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)ParticleRun.y) return;
    Card c = (Card)0;
    SortKey k = Keys[id.x];
    if (k.depth > -1e29) c = Cards[((uint)ParticleRun.x + k.at) % (uint)ParticleRun.z];
    Sorted[id.x] = c;
}

[shader("fragment")]
float4 AlphaPagesPS(ParticleLit v) : SV_Target0
{
    float4 c = ParticlePictured(v);
    return float4(c.rgb * v.at.w, c.a);
}
[shader("fragment")]
float4 AdditivePagesPS(ParticleLit v) : SV_Target0
{
    float4 c = ParticlePictured(v);
    return float4(Encode(min(ParticleGlowPictured(v, c, Linear(c.rgb)), 1)), 1);
}
[shader("fragment")]
float4 AlphaPS(ParticleLit v) : SV_Target0
{
    return float4(v.color.rgb * v.at.w, v.color.a * ParticleCover(v));
}
[shader("fragment")]
float4 AdditivePS(ParticleLit v) : SV_Target0
{
    return float4(Encode(min(ParticleGlow(v, Linear(v.color.rgb)), 1)), 1);
}
