#ifndef CODEX_MATERIAL_MAPS
#define CODEX_MATERIAL_MAPS
// A surface's material maps (CodexEngine.Rendering.MaterialMaps), packed so most surfaces cost one texture read over their
// colour:
//   relief   r: normal along +v, g: roughness, b: ambient occlusion, a: normal along +u   (signed values as v * .5 + .5)
//   detail   rgb: metalness, a: height (1 the surface, 0 its full depth below), only for surfaces that need either
// The relief's smaller levels carry the roughness of the bumps averaged away in them, so far surfaces neither glitter nor
// turn to plastic. No tangents are stored in the meshes: the frame comes from the screen derivatives of position and uv.
// The caller passes the textures' gradients, so all of it may stand in a branch: take MaterialFrameOf before the first one.

struct MaterialFrame
{
    float3 normal;     // the mesh's unit normal
    float3 across;     // uv.x and uv.y per world unit along the surface: vectors in the world
    float3 along;
    float2 dx, dy;     // the uv's screen derivatives
};

// The position's and uv's screen derivatives make the frame; a surface without a usable uv gets a zero one (its normal stays).
MaterialFrame MaterialFrameOf(float3 position, float3 normal, float2 uv)
{
    MaterialFrame f;
    float3 px = ddx(position), py = ddy(position);
    f.normal = normal; f.dx = ddx(uv); f.dy = ddy(uv);
    float3 a = cross(py, normal), b = cross(normal, px);
    float area = dot(px, a);
    float inverse = abs(area) > 1e-14 ? 1 / area : 0;
    f.across = (a * f.dx.x + b * f.dy.x) * inverse;
    f.along = (a * f.dx.y + b * f.dy.y) * inverse;
    return f;
}

// The frame of a flat layer laid over the ground from above, uv = position.xz * scale: no derivatives of the mesh's needed.
MaterialFrame GroundFrameOf(float3 normal, float2 dx, float2 dy, float scale)
{
    MaterialFrame f;
    f.normal = normal; f.dx = dx * scale; f.dy = dy * scale;
    f.across = float3(scale, 0, 0); f.along = float3(0, 0, scale);
    return f;
}

struct MaterialTexel { float2 slope; float roughness, occlusion; };
MaterialTexel ReliefOf(float4 relief)
{
    MaterialTexel t;
    t.slope = relief.ar * 2 - 1; t.roughness = relief.g; t.occlusion = relief.b;
    return t;
}

// The mesh's normal bent by the map's. strength: 1 as authored, 0 flat.
float3 BendNormal(MaterialFrame f, float2 slope, float strength)
{
    float2 s = slope * strength;
    float up = sqrt(saturate(1 - dot(s, s)));
    float3 n = f.normal * max(up, .05)
             + f.across * (s.x * rsqrt(max(dot(f.across, f.across), 1e-12)))
             + f.along * (s.y * rsqrt(max(dot(f.along, f.along), 1e-12)));
    return normalize(n);
}

// Parallax occlusion: where the ray from the eye meets the height field under the surface. Returns the uv's shift.
// toEye: unit vector to the eye; depth: metres between height 1 and 0, faded to 0 by the caller with distance (the steps
// fall with it, so the fade saves their cost as well). The heights are read at one level taken from the gradients, in alpha or in red.
float2 ParallaxShift(Sampler2D heights, float2 uv, MaterialFrame f, float3 toEye, float depth, float texels, bool inRed = false)
{
    float facing = max(dot(toEye, f.normal), .18);     // (at grazing angles the shift is held, or it smears)
    // The way over the surface, in uv, a ray covers while it sinks through the whole depth.
    float2 reach = -float2(dot(toEye, f.across), dot(toEye, f.along)) * (depth / facing);
    float level = max(0, .5 * log2(max(dot(f.dx, f.dx), dot(f.dy, f.dy)) * texels * texels + 1e-12));
    // As many steps as the shift is texels long at that level, 4 to 16: a short shift needs few.
    int steps = (int)clamp(length(reach) * texels * exp2(-level) * .5, 4, 16);
    float stride = 1.0 / steps, below = 0, before = 0, last = 0;
    float2 at = uv;
    [loop] for (int i = 0; i <= steps; i++)
    {
        float4 texel = heights.SampleLevel(at, level);
        float ground = 1 - (inRed ? texel.r : texel.a);
        if (below >= ground)
        {
            // Between the last step over the field and this one under it: where the two lines cross.
            float under = below - ground, over = last - before;
            float share = under / max(under + over, 1e-4);
            return reach * (below - stride * (i > 0 ? share : 0));
        }
        last = ground; before = below;
        below += stride; at = uv + reach * below;
    }
    return reach;
}
#endif
