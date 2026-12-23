#ifndef CODEX_MATERIAL_SURFACE
#define CODEX_MATERIAL_SURFACE
// What a material file (CodexEngine.Runtime.Content.MaterialFile) makes of a point of a surface: StockMaterial. The frame that draws it and
// the light on it are MaterialPasses.inc.slang's. CodexEngine.Rendering.MaterialLibrary writes the buffer, a row for each material.
#include "Legacy.inc.slang"
#include "Lighting.inc.slang"
#include "MaterialMaps.inc.slang"

struct MaterialRow
{
    float4 baseColor;    // linear, with alpha
    float4 glow;         // linear; w: cut out below this alpha, 0: not
    float4 factors;      // metalness, roughness, how much of the normal map, of the occlusion map
    float4 coat;         // clear coat, its roughness; the height map's depth in metres; how much of the fine maps
    float4 tint;         // multiplies the displayed colour; w: how far light goes through
    // Places in the texture table, -1 for none.
    int4 colorMaps;      // colour, metalness and roughness, normal, occlusion
    int4 moreMaps;       // glow, height, fine colour, fine normal
    int4 packed;         // relief, detail (MaterialMaps); the flags below; the shading below
    // How each map lies on the uvs, in the order above: u' = x*u + y*v, v' = z*u + w*v, and then moved, two maps to a line.
    float4 turns[10];
    float4 shifts[5];
};
[[vk::binding(4, 0)]] StructuredBuffer<MaterialRow> Materials;
[[vk::binding(0, 1)]] Sampler2D MaterialTextures[];
#define MaterialTexture(place) MaterialTextures[NonUniformResourceIndex((uint)(place))]

// packed.z
static const int MaterialMeshColors = 1, MaterialDoubleSided = 2, MaterialMoved = 4, MaterialCoverage = 8, MaterialMissing = 16;
// packed.w
static const int ShadingLit = 0, ShadingUnlit = 1, ShadingSkin = 2, ShadingHair = 3, ShadingGlass = 4, ShadingFoliage = 5;

// What a surface function is given.
struct MaterialPoint
{
    float3 position;     // in the world
    float3 normal;       // the mesh's, unit, on the side that is seen
    float3 toEye;        // unit
    float2 uv;
    float4 color;        // the mesh's own colour, as it is displayed
    MaterialFrame frame; // how the uvs lie on the surface, and their derivatives
    float distance;      // to the eye
    int material;        // the row in Materials
    // The entity's own changes (MeshRef, MaterialTweak).
    float3 tint;         // multiplies the displayed colour
    float3 glow;         // multiplies what shines
    float roughness;     // multiplies the roughness
    float4 custom;       // means what the material's own effect says
    float3 local;        // the place in the mesh, before the entity turns, sizes and moves it (with bones: as they pose it)
    float3 origin;       // where the entity stands
    float2 pixel;        // on the target
    float depth;         // along the view, metres
};

// What a function that moves vertices is given (MATERIAL_MOVE): the same names where a vertex has the same.
struct MaterialCorner
{
    float3 position, normal;
    float2 uv;
    float4 color, custom;
    float3 local, origin;
};

// What it answers.
struct MaterialSurface
{
    float3 color;        // linear
    float alpha;         // how much of it covers what is behind (materials seen through only)
    float cut;           // below 0 the point is not there
    float3 normal;       // unit, in the world
    float metalness, roughness, occlusion;
    float3 glow;         // linear radiance
    float coat, coatRoughness, scatter;
    int shading;
};

float2 MaterialUv(int material, int slot, float2 uv, bool move)
{
    float4 turn = Materials[material].turns[slot], shift = Materials[material].shifts[slot >> 1];
    float2 to = float2(dot(turn.xy, uv), dot(turn.zw, uv));
    return move ? to + ((slot & 1) != 0 ? shift.zw : shift.xy) : to;
}

// One of a material's maps. The gradients are the frame's, so it may stand in a branch.
float4 MaterialRead(MaterialPoint p, int place, int slot, float2 uv, bool moved)
{
    if (!moved) return MaterialTexture(place).SampleGrad(uv, p.frame.dx, p.frame.dy);
    return MaterialTexture(place).SampleGrad(MaterialUv(p.material, slot, uv, true), MaterialUv(p.material, slot, p.frame.dx, false), MaterialUv(p.material, slot, p.frame.dy, false));
}

// The frame of a map that lies turned on the uvs.
MaterialFrame MaterialTurned(MaterialPoint p, int slot, bool moved)
{
    MaterialFrame f = p.frame;
    if (!moved) return f;
    float4 turn = Materials[p.material].turns[slot];
    f.across = p.frame.across * turn.x + p.frame.along * turn.y;
    f.along = p.frame.across * turn.z + p.frame.along * turn.w;
    return f;
}

// How far the uvs shift for the eye to look into a height map: ParallaxShift of MaterialMaps.inc.slang for a map out of the table,
// in the red channel or (a packed detail map) in alpha.
float2 MaterialParallax(MaterialPoint p, int place, int slot, bool inAlpha, float depth, bool moved)
{
    depth *= 1 - saturate((p.distance - 12) / 12);
    if (depth <= 0) return 0;
    float2 size;
    MaterialTexture(place).GetDimensions(size.x, size.y);
    float2 dx = MaterialUv(p.material, slot, p.frame.dx, false) * size, dy = MaterialUv(p.material, slot, p.frame.dy, false) * size;
    float level = max(0, .5 * log2(max(dot(dx, dx), dot(dy, dy)) + 1e-12));
    float facing = max(dot(p.toEye, p.normal), .18);
    float2 reach = -float2(dot(p.toEye, p.frame.across), dot(p.toEye, p.frame.along)) * (depth / facing);
    int steps = (int)clamp(length(MaterialUv(p.material, slot, reach, false) * size) * exp2(-level) * .5, 4, 16);
    float stride = 1.0 / steps, below = 0, before = 0, last = 0;
    [loop] for (int i = 0; i <= steps; i++)
    {
        float4 texel = MaterialTexture(place).SampleLevel(MaterialUv(p.material, slot, p.uv + reach * below, true), level);
        float ground = 1 - (inAlpha ? texel.a : texel.r);
        if (below >= ground)
        {
            float under = below - ground, over = last - before;
            return reach * (below - stride * (i > 0 ? under / max(under + over, 1e-4) : 0));
        }
        last = ground; before = below;
        below += stride;
    }
    return reach;
}

// The displayed colour before any light, with alpha; the uvs already shifted.
float4 MaterialColor(MaterialPoint p, float2 uv, bool moved)
{
    int flags = Materials[p.material].packed.z, map = Materials[p.material].colorMaps.x;
    float4 texel = map >= 0 ? MaterialRead(p, map, 0, uv, moved) : 1;
    float4 mesh = (flags & MaterialMeshColors) != 0 ? p.color : 1;
    return float4(texel.rgb * mesh.rgb * Materials[p.material].tint.rgb * p.tint, texel.a * mesh.a * Materials[p.material].baseColor.a);
}

float MaterialCut(int material, float alpha) { return Materials[material].glow.w > 0 ? alpha - Materials[material].glow.w : 1; }

// Below 0 where the stock material is cut out: all a shadow asks.
float StockCut(MaterialPoint p)
{
    if (Materials[p.material].glow.w <= 0) return 1;
    return MaterialCut(p.material, MaterialColor(p, p.uv, (Materials[p.material].packed.z & MaterialMoved) != 0).a);
}

MaterialSurface StockMaterial(MaterialPoint p)
{
    MaterialSurface s;
    float4 factors = Materials[p.material].factors, coat = Materials[p.material].coat;
    int4 maps = Materials[p.material].colorMaps, more = Materials[p.material].moreMaps, packed = Materials[p.material].packed;
    bool moved = (packed.z & MaterialMoved) != 0;
    s.metalness = factors.x; s.roughness = factors.y; s.occlusion = 1; s.normal = p.normal;
    s.coat = coat.x; s.coatRoughness = coat.y; s.scatter = Materials[p.material].tint.w; s.shading = packed.w;
    if ((packed.z & MaterialMissing) != 0)
    {
        // A material that cannot be read is not to be overlooked.
        float3 at = floor(p.position * 4 + .01);
        s.color = frac((at.x + at.y + at.z) * .5) > .25 ? float3(1, 0, .8) : float3(.02, .02, .02);
        s.glow = 0; s.alpha = s.cut = 1; s.shading = ShadingUnlit;
        return s;
    }

    float2 uv = p.uv;
    if (coat.z > 0)
    {
        if (more.y >= 0) uv += MaterialParallax(p, more.y, 5, false, coat.z, moved);
        else if (packed.y >= 0) uv += MaterialParallax(p, packed.y, 9, true, coat.z, moved);
    }

    float4 color = MaterialColor(p, uv, moved);
    s.cut = MaterialCut(p.material, color.a);
    s.alpha = (packed.z & MaterialCoverage) != 0 ? saturate(color.a) : 1;

    if (packed.x >= 0)
    {
        MaterialTexel relief = ReliefOf(MaterialRead(p, packed.x, 8, uv, moved));
        s.roughness = relief.roughness; s.occlusion = relief.occlusion;
        s.normal = BendNormal(MaterialTurned(p, 8, moved), relief.slope, 1);
        if (packed.y >= 0) s.metalness = MaterialRead(p, packed.y, 9, uv, moved).r;
    }
    else
    {
        if (maps.y >= 0) { float2 read = MaterialRead(p, maps.y, 1, uv, moved).gb; s.roughness *= read.x; s.metalness *= read.y; }
        if (maps.z >= 0)
        {
            float2 bend = MaterialRead(p, maps.z, 2, uv, moved).rg * 2 - 1;
            s.normal = BendNormal(MaterialTurned(p, 2, moved), float2(bend.x, -bend.y), factors.z);
        }
        if (maps.w >= 0) s.occlusion = 1 + (MaterialRead(p, maps.w, 3, uv, moved).r - 1) * factors.w;
    }
    if (more.z >= 0) color.rgb *= lerp(1, MaterialRead(p, more.z, 6, uv, moved).rgb * 2, coat.w);
    if (more.w >= 0)
    {
        float2 bend = MaterialRead(p, more.w, 7, uv, moved).rg * 2 - 1;
        MaterialFrame f = MaterialTurned(p, 7, moved);
        f.normal = s.normal;
        s.normal = BendNormal(f, float2(bend.x, -bend.y), coat.w);
    }
    s.color = SrgbToLinear(color.rgb) * Materials[p.material].baseColor.rgb;
    s.glow = Materials[p.material].glow.rgb * p.glow;
    if (more.x >= 0) s.glow *= SrgbToLinear(MaterialRead(p, more.x, 4, uv, moved).rgb);
    s.roughness = saturate(s.roughness * p.roughness);
    return s;
}
#endif
