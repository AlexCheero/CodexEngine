// GPU instance culling (GpuInstanceCulling): one thread per instance tests its bounding sphere against every view of the
// frame (the camera's frustum, each shadow cascade's caster volume) and copies the instance into that view's run of its
// group in the output stream, counting it into the group's indirect draws. Reset runs first and puts the draws back to
// what the CPU wrote, with no instances. In the camera's view (view 0) a group may also be occlusion culled: its instances'
// spheres are tested against a depth pyramid (DepthPyramid, the farthest eye depth per texel) of an earlier picture, by that
// picture's view and projection.
//! technique Reset
//!   pass P0 compute=ResetArguments
//! technique Cull
//!   pass P0 compute=CullInstances

#define MAX_VIEWS 8
// Per group, 24 words: the bounding sphere in model space (centre, radius; float bits), its first instance in the input
// and output runs, its instance count, two unused, then per view its first indirect draw and the number of draws (none:
// the group is not drawn in that view). Word 6: 1 when the group is occlusion culled in view 0.
#define GROUP_WORDS 24
// VkDrawIndexedIndirectCommand: index count, instance count, first index, vertex offset, first instance.
#define DRAW_WORDS 5

// The frame's instances as the CPU wrote them (the input vertex stream); each starts with its world matrix's four rows.
[[vk::binding(5, 0)]] StructuredBuffer<float4> SourceInstances;
// Each instance's group.
[[vk::binding(6, 0)]] StructuredBuffer<uint> InstanceGroups;
[[vk::binding(7, 0)]] StructuredBuffer<uint> CullGroups;
// The draws as the CPU wrote them (instance counts zero) in the order they are drawn, then per draw as the groups name
// them its place in that order; and the ones the draws read.
[[vk::binding(8, 0)]] StructuredBuffer<uint> ArgumentTemplate;
[[vk::binding(9, 0)]] RWStructuredBuffer<uint> DrawArguments;
// The output stream: per view a run as long as the input, each group's visible instances packed from its first.
[[vk::binding(10, 0)]] RWStructuredBuffer<float4> CulledInstances;
// Per instance a world-space sphere that replaces its group's (a ragdoll's, a posed corpse's), or a negative radius for none.
[[vk::binding(11, 0)]] StructuredBuffer<float4> InstanceBounds;

// The depth pyramid: per level its texels row-major, the levels one after another (DepthPyramid.Buffer).
[[vk::binding(12, 0)]] StructuredBuffer<float> OcclusionPyramid;

#define MAX_LEVELS 16

float4 CullPlanes[MAX_VIEWS * 6];   // per view six planes facing inward, normalised: inside where dot(n, p) + d >= 0
float4 CullCounts;                  // instances, views, float4s per instance, words of the draws
float4 CullLayout;                  // instances per view run of the output, 1: instances start with the matrix's columns
float4 HoldPlanes[MAX_VIEWS * 4];   // per view four planes facing inward: what lies wholly inside them it draws alone
float4 HeldBy[MAX_VIEWS];           // x: the views (bits) whose held instances this view leaves out
float4x4 OcclusionView;             // the pyramid's picture: its view (world to eye space; row vectors, as XNA)
float4x4 OcclusionProjection;       // and its projection, without jitter (w: the eye depth the picture holds)
float4 OcclusionInfo;               // the picture's width and height in pixels, the pyramid's levels, 1 when occlusion is on
float4 OcclusionLevels[MAX_LEVELS]; // per level: its first float in the pyramid, its width, its height

// Whether a world sphere stood wholly behind the pyramid's picture: its nearest eye depth beyond the farthest depth of every
// texel its projected bounds cover. Unknown (false) for a sphere reaching to the eye's plane or past the picture's edges.
bool Occluded(float3 centre, float radius)
{
    if (!(radius < 1e30)) return false;   // infinite: never culled
    float3 c = mul(float4(centre, 1), OcclusionView).xyz;
    // The eye depth is the projection's w, linear in eye space: the sphere's nearest is the centre's less the radius times
    // the length of w's gradient.
    float3 wAxis = float3(OcclusionProjection[0][3], OcclusionProjection[1][3], OcclusionProjection[2][3]);
    float nearest = mul(float4(c, 1), OcclusionProjection).w - radius * length(wAxis);
    if (nearest <= 1e-3) return false;
    // The eye-space box about the sphere, projected: its corners' bounds hold the sphere's outline.
    float2 lo = float2(1e30, 1e30), hi = float2(-1e30, -1e30);
    for (uint k = 0; k < 8; k++)
    {
        float3 corner = c + radius * float3((k & 1) != 0 ? 1 : -1, (k & 2) != 0 ? 1 : -1, (k & 4) != 0 ? 1 : -1);
        float4 clip = mul(float4(corner, 1), OcclusionProjection);
        if (clip.w <= 1e-3) return false;
        float2 ndc = clip.xy / clip.w;
        lo = min(lo, ndc); hi = max(hi, ndc);
    }
    // To pixels (x right, y down), a pixel wider on each side for the picture's sub-pixel jitter and rounding.
    float2 size = OcclusionInfo.xy;
    float2 p0 = float2(lo.x * 0.5 + 0.5, 0.5 - hi.y * 0.5) * size - 1;
    float2 p1 = float2(hi.x * 0.5 + 0.5, 0.5 - lo.y * 0.5) * size + 1;
    // Partly outside the picture: what stands there was not drawn.
    if (p0.x < 0 || p0.y < 0 || p1.x >= size.x || p1.y >= size.y) return false;
    uint2 a = (uint2)p0, b = (uint2)p1;
    uint extent = max(b.x - a.x, b.y - a.y) + 1;
    // The level whose texels (2^(level + 1) pixels) are at least as wide as the bounds: at most 2x2 of them cover it.
    uint levels = (uint)OcclusionInfo.z;
    uint level = extent <= 1 ? 0 : firstbithigh(extent - 1);
    level = min(level, levels - 1);
    float4 info = OcclusionLevels[level];
    uint shift = level + 1, row = (uint)info.y, at = (uint)info.x;
    uint2 t0 = a >> shift, t1 = min(b >> shift, uint2((uint)info.y - 1, (uint)info.z - 1));
    float farthest = 0;
    for (uint y = t0.y; y <= t1.y; y++)
        for (uint x = t0.x; x <= t1.x; x++)
            farthest = max(farthest, OcclusionPyramid[at + y * row + x]);
    // A margin for the picture's half-float depth (11 significant bits) and a few centimetres.
    return nearest > farthest * (1 + 1.0 / 256) + 0.05;
}

[shader("compute")]
[numthreads(64, 1, 1)]
void ResetArguments(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)CullCounts.w) return;
    DrawArguments[id.x] = ArgumentTemplate[id.x];
}

[shader("compute")]
[numthreads(64, 1, 1)]
void CullInstances(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= (uint)CullCounts.x) return;
    uint stride = (uint)CullCounts.z, views = (uint)CullCounts.y, run = (uint)CullLayout.x;
    uint g = InstanceGroups[i] * GROUP_WORDS;
    float4 sphere = asfloat(uint4(CullGroups[g], CullGroups[g + 1], CullGroups[g + 2], CullGroups[g + 3]));
    uint first = CullGroups[g + 4];
    uint source = i * stride;
    float4 x = SourceInstances[source], y = SourceInstances[source + 1], z = SourceInstances[source + 2], t = SourceInstances[source + 3];
    // Row vectors (XNA): p' = p.x * x + p.y * y + p.z * z + t; the radius grows by the largest axis scale.
    float3 centre = sphere.x * x.xyz + sphere.y * y.xyz + sphere.z * z.xyz + t.xyz;
    float radius = sphere.w * sqrt(max(dot(x.xyz, x.xyz), max(dot(y.xyz, y.xyz), dot(z.xyz, z.xyz))));
    if (CullLayout.y > 0)
    {
        // The first three elements are the matrix's columns (a 3x4 affine transform): p'.x = dot(p, x.xyz) + x.w.
        centre = float3(dot(sphere.xyz, x.xyz) + x.w, dot(sphere.xyz, y.xyz) + y.w, dot(sphere.xyz, z.xyz) + z.w);
        float3 a = float3(x.x, y.x, z.x), b = float3(x.y, y.y, z.y), c = float3(x.z, y.z, z.z);
        radius = sphere.w * sqrt(max(dot(a, a), max(dot(b, b), dot(c, c))));
    }
    // An infinite radius is never culled.
    float4 own = InstanceBounds[i];
    if (own.w >= 0) { centre = own.xyz; radius = own.w; }
    uint holding = 0;   // the views so far that hold it whole
    for (uint v = 0; v < views; v++)
    {
        uint heldBy = (uint)HeldBy[v].x;
        bool held = (holding & heldBy) != 0;
        if (HeldBy[v].y > 0)
        {
            bool whole = true;
            for (uint h = 0; h < 4; h++)
            {
                float4 plane = HoldPlanes[v * 4 + h];
                if (dot(plane.xyz, centre) + plane.w <= radius) whole = false;
            }
            if (whole) holding |= 1u << v;
        }
        if (held) continue;
        uint draws = CullGroups[g + 8 + v * 2 + 1];
        if (draws == 0) continue;
        bool inside = true;
        for (uint p = 0; p < 6; p++)
        {
            float4 plane = CullPlanes[v * 6 + p];
            if (dot(plane.xyz, centre) + plane.w < -radius) inside = false;
        }
        if (!inside) continue;
        if (v == 0 && OcclusionInfo.w > 0 && CullGroups[g + 6] != 0 && Occluded(centre, radius)) continue;
        // Every draw of the group (one per surface) counts the instance; the first one's count is its slot.
        uint places = (uint)CullCounts.w + CullGroups[g + 8 + v * 2];
        uint slot;
        InterlockedAdd(DrawArguments[ArgumentTemplate[places] * DRAW_WORDS + 1], 1u, slot);
        for (uint k = 1; k < draws; k++)
            InterlockedAdd(DrawArguments[ArgumentTemplate[places + k] * DRAW_WORDS + 1], 1u);
        uint target = (v * run + first + slot) * stride;
        for (uint w = 0; w < stride; w++) CulledInstances[target + w] = SourceInstances[source + w];
    }
}
