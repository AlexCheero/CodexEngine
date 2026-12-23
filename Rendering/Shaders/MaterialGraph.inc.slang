#ifndef CODEX_MATERIAL_GRAPH
#define CODEX_MATERIAL_GRAPH
// What the nodes of a shader graph call (CodexEngine.Runtime.ShaderGraphs.ShaderGraphNodes, Docs/ShaderGraph.md): the generated
// source takes it after MaterialSurface.inc.slang. An effect written by hand may as well.

// ---------------------------------------------------------------- the surface
// What the Output's inputs that are given nothing are, where the material's own fields are not read.
MaterialSurface GraphPlain(MaterialPoint p)
{
    MaterialSurface s;
    s.color = SrgbToLinear(p.tint); s.alpha = s.cut = 1; s.normal = p.normal;
    s.metalness = 0; s.roughness = saturate(p.roughness); s.occlusion = 1; s.glow = 0;
    s.coat = 0; s.coatRoughness = .1; s.scatter = Materials[p.material].tint.w; s.shading = Materials[p.material].packed.w;
    return s;
}
// An alpha counts only for a material that is seen through.
float GraphCoverage(MaterialPoint p, float alpha) { return (Materials[p.material].packed.z & MaterialCoverage) != 0 ? saturate(alpha) : 1; }
// As long as 1; one without a direction is the mesh's.
float3 GraphUnit(float3 n, float3 mesh) { float square = dot(n, n); return square > 1e-12 ? n * rsqrt(square) : mesh; }
float GraphFresnel(float3 normal, float3 toEye, float power) { return pow(max(1 - saturate(dot(GraphUnit(normal, toEye), toEye)), 0), max(power, 1e-3)); }

#ifdef GRAPH_DEPTH
// The solid surfaces' eye depth in alpha (ScreenSpaceAmbientOcclusion.Surfaces), which MaterialDraws gives to what is drawn over them.
//! sampler MaterialSceneDepth filter=Point address=Clamp
[[vk::binding(31, 0)]] Sampler2D MaterialSceneDepth;
float MaterialSceneDepthShare;   // 1 when there is one
float GraphDepthFade(MaterialPoint p, float metres)
{
    if (MaterialSceneDepthShare <= 0) return 1;
    return saturate((MaterialSceneDepth.Load(int3((int2)p.pixel, 0)).a - p.depth) / max(metres, 1e-4));
}
#endif

// ---------------------------------------------------------------- colours
float4 GraphColour(float4 displayed) { return float4(SrgbToLinear(displayed.rgb), displayed.a); }
float3 GraphMultiply(float3 a, float3 b) { return a * b; }
float3 GraphAdd(float3 a, float3 b) { return a + b; }
float3 GraphScreen(float3 a, float3 b) { return 1 - (1 - a) * (1 - b); }
float3 GraphOverlay(float3 a, float3 b) { return lerp(2 * a * b, 1 - 2 * (1 - a) * (1 - b), step(.5, a)); }
// Turned about the grey axis: the brightness of grey stays, that of a colour nearly.
float3 GraphHue(float3 c, float turn)
{
    float sine, cosine;
    sincos(turn * 6.28318531, sine, cosine);
    float3 axis = float3(.57735027, .57735027, .57735027);
    return max(c * cosine + cross(axis, c) * sine + axis * (dot(axis, c) * (1 - cosine)), 0);
}

// ---------------------------------------------------------------- uvs
float2 GraphTurned(float2 uv, float angle, float2 center)
{
    float sine, cosine;
    sincos(angle, sine, cosine);
    uv -= center;
    return float2(uv.x * cosine - uv.y * sine, uv.x * sine + uv.y * cosine) + center;
}
float2 GraphPolar(float2 d) { return float2(length(d), dot(d, d) > 1e-12 ? atan2(d.y, d.x) / 6.28318531 + .5 : 0); }
float2 GraphFlipbook(float2 uv, float columns, float rows, float frame)
{
    float2 cells = max(floor(float2(columns, rows)), 1);
    float at = floor(frame), all = cells.x * cells.y;
    at -= all * floor(at / all);
    return (saturate(uv) + float2(at - cells.x * floor(at / cells.x), floor(at / cells.x))) / cells;
}
// How far the uv shifts for the eye to look into a height map (red; MaterialMaps.inc.slang), fading out by 24 m.
float2 GraphParallax(MaterialPoint p, Sampler2D heights, float2 uv, float metres)
{
    float2 size;
    heights.GetDimensions(size.x, size.y);
    MaterialFrame f = MaterialFrameOf(p.position, p.normal, uv);
    float depth = metres * (1 - saturate((p.distance - 12) / 12));
    if (depth <= 0) return 0;
    return ParallaxShift(heights, uv, f, p.toEye, depth, max(size.x, size.y), true);
}

// ---------------------------------------------------------------- textures from three sides
float3 GraphSides(float3 normal, float sharpness)
{
    float3 sides = pow(max(abs(normal), 1e-4), max(sharpness, 1));
    return sides / (sides.x + sides.y + sides.z);
}
float4 GraphTriplanar(Sampler2D map, float3 at, float3 normal, float sharpness)
{
    float3 sides = GraphSides(normal, sharpness);
    return map.Sample(at.zy * float2(1, -1)) * sides.x + map.Sample(at.xz) * sides.y + map.Sample(at.xy * float2(1, -1)) * sides.z;
}

// ---------------------------------------------------------------- normals: a bump has x along u, y up in the picture (against v), z out
float3 GraphUnpack(float3 color)
{
    float2 bend = color.xy * 2 - 1;
    return float3(bend, sqrt(saturate(1 - dot(bend, bend))));
}
float3 GraphStrength(float3 bump, float strength) { return normalize(float3(bump.xy * strength, max(bump.z, 1e-3))); }
float3 GraphToWorld(MaterialPoint p, float3 bump, float2 uv)
{
    bump = GraphUnit(bump, float3(0, 0, 1));
    return BendNormal(MaterialFrameOf(p.position, p.normal, uv), float2(bump.x, -bump.y), 1);
}
// By how the height changes from pixel to pixel over the surface.
float3 GraphFromHeight(MaterialPoint p, float height)
{
    float3 px = ddx(p.position), py = ddy(p.position);
    float3 a = cross(py, p.normal), b = cross(p.normal, px);
    float area = dot(px, a);
    float3 slope = (a * ddx(height) + b * ddy(height)) * sign(area);
    return GraphUnit(p.normal * abs(area) - slope, p.normal);
}
// Each side's bump leant on the mesh's normal, by the axes GraphTriplanar lays the picture along (v goes down on the two upright sides).
float3 GraphTriplanarNormal(Sampler2D map, float3 at, float3 normal, float sharpness, float strength)
{
    float3 sides = GraphSides(normal, sharpness);
    float2 x = (map.Sample(at.zy * float2(1, -1)).rg * 2 - 1) * strength;
    float2 y = (map.Sample(at.xz).rg * 2 - 1) * strength;
    float2 z = (map.Sample(at.xy * float2(1, -1)).rg * 2 - 1) * strength;
    float3 bent = normal + float3(0, x.y, x.x) * sides.x + float3(y.x, 0, -y.y) * sides.y + float3(z.x, z.y, 0) * sides.z;
    return GraphUnit(bent, normal);
}

// ---------------------------------------------------------------- patterns: by whole numbers, so every device has the same
uint GraphMix(uint x) { x = (x ^ 61) ^ (x >> 16); x *= 9; x ^= x >> 4; x *= 0x27d4eb2d; return x ^ (x >> 15); }
uint GraphSeed(int2 cell) { return GraphMix((uint)cell.x + GraphMix((uint)cell.y)); }
uint GraphSeed3(int3 cell) { return GraphMix((uint)cell.x + GraphMix((uint)cell.y + GraphMix((uint)cell.z))); }
float GraphShare(uint seed) { return (seed & 0xffffff) / 16777215.0; }
float GraphRandom(float2 at) { return GraphShare(GraphMix(asuint(at.x) + GraphMix(asuint(at.y)))); }

float GraphValueNoise(float2 at)
{
    float2 cell = floor(at), f = at - cell;
    int2 c = (int2)cell;
    f = f * f * (3 - 2 * f);
    return lerp(lerp(GraphShare(GraphSeed(c)), GraphShare(GraphSeed(c + int2(1, 0))), f.x),
        lerp(GraphShare(GraphSeed(c + int2(0, 1))), GraphShare(GraphSeed(c + int2(1, 1))), f.x), f.y);
}
float GraphNoise3(float3 at)
{
    float3 cell = floor(at), f = at - cell;
    int3 c = (int3)cell;
    f = f * f * (3 - 2 * f);
    float low = lerp(lerp(GraphShare(GraphSeed3(c)), GraphShare(GraphSeed3(c + int3(1, 0, 0))), f.x),
        lerp(GraphShare(GraphSeed3(c + int3(0, 1, 0))), GraphShare(GraphSeed3(c + int3(1, 1, 0))), f.x), f.y);
    float high = lerp(lerp(GraphShare(GraphSeed3(c + int3(0, 0, 1))), GraphShare(GraphSeed3(c + int3(1, 0, 1))), f.x),
        lerp(GraphShare(GraphSeed3(c + int3(0, 1, 1))), GraphShare(GraphSeed3(c + int3(1, 1, 1))), f.x), f.y);
    return lerp(low, high, f.z);
}
float GraphSlope(int2 cell, float2 from)
{
    float sine, cosine;
    sincos(GraphShare(GraphSeed(cell)) * 6.28318531, sine, cosine);
    return dot(float2(cosine, sine), from);
}
float GraphGradientNoise(float2 at)
{
    float2 cell = floor(at), f = at - cell;
    int2 c = (int2)cell;
    float2 s = f * f * f * (f * (f * 6 - 15) + 10);
    float n = lerp(lerp(GraphSlope(c, f), GraphSlope(c + int2(1, 0), f - float2(1, 0)), s.x),
        lerp(GraphSlope(c + int2(0, 1), f - float2(0, 1)), GraphSlope(c + int2(1, 1), f - float2(1, 1)), s.x), s.y);
    return saturate(n * .7071 + .5);
}
float GraphFbm(float2 at, int octaves, float gain)
{
    float sum = 0, whole = 0, share = 1;
    [loop] for (int i = 0; i < octaves; i++)
    {
        sum += (GraphGradientNoise(at) - .5) * share; whole += share;
        share *= gain; at = at * 2 + float2(17.3, 9.1);
    }
    return saturate(sum / max(whole, 1e-5) + .5);
}
float2 GraphScattered(int2 cell, float scatter)
{
    uint seed = GraphSeed(cell);
    return .5 + (float2(GraphShare(seed), GraphShare(GraphMix(seed))) - .5) * saturate(scatter);
}
// The nearest point's distance, the distance to the edge between it and the next cell, the cell's own number.
float3 GraphVoronoi(float2 at, float scatter)
{
    float2 cell = floor(at), f = at - cell, nearest = 0;
    int2 c = (int2)cell, its = 0;
    float least = 64;
    [loop] for (int y = -1; y <= 1; y++)
        [loop] for (int x = -1; x <= 1; x++)
        {
            int2 o = int2(x, y);
            float2 to = (float2)o + GraphScattered(c + o, scatter) - f;
            float square = dot(to, to);
            if (square < least) { least = square; nearest = to; its = o; }
        }
    float edge = 64;
    [loop] for (int v = -2; v <= 2; v++)
        [loop] for (int u = -2; u <= 2; u++)
        {
            int2 o = its + int2(u, v);
            float2 to = (float2)o + GraphScattered(c + o, scatter) - f, between = to - nearest;
            if (dot(between, between) > 1e-6) edge = min(edge, dot((nearest + to) * .5, normalize(between)));
        }
    return float3(sqrt(least), edge, GraphShare(GraphMix(GraphSeed(c + its) + 7)));
}
float GraphChecker(float2 at) { float2 c = floor(at); return abs(c.x + c.y - 2 * floor((c.x + c.y) * .5)); }
#endif
