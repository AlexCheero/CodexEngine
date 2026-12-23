#ifndef CODEX_DECALS
#define CODEX_DECALS
// Decals (CodexEngine.Rendering.DecalRenderer): boxes drawn over the finished opaque scene; each pixel finds the surface behind it
// from the frame's depth and reads the decal's maps where that lies in the box. The effect adds a pixel stage with its own light:
//
//     DecalSurface s;
//     if (!DecalAt(v, DecalTable(v.maps.x), DecalTable(v.maps.y), DecalTable(v.maps.z), s)) discard;
//     return float4(s.albedo*light + s.emission, 1) * s.coverage;   // premultiplied; DecalRenderer blends it
//
// Define DECAL_DEPTH_SAMPLER as the binding of the depth. With DECAL_TABLE defined, the maps are read out of the device's texture
// table by their places; the technique for devices without it names three samplers of its own and passes those. No derivatives.
#include "ViewRays.inc.slang"
#include "MaterialMaps.inc.slang"
//! sampler DecalDepths filter=Point address=Clamp
[[vk::binding(DECAL_DEPTH_SAMPLER, 0)]] Sampler2D DecalDepths;
#ifdef DECAL_TABLE
[[vk::binding(0, 1)]] Sampler2D DecalMaps[];
#define DecalTable(place) DecalMaps[NonUniformResourceIndex((uint)((place)+.5))]
#endif
float4x4 DecalClip;   // from places reckoned from the eye to clip space

// A corner of the box (-1..1) and DecalRenderer.Instance.
struct DecalVertex
{
    float3 corner : POSITION0;
    float4 x : TEXCOORD1;         // rows from places reckoned from the eye into the box, -1..1 along its right, up and out
    float4 y : TEXCOORD2;
    float4 z : TEXCOORD3;
    float4 tint : TEXCOORD4;      // times the picture's display-encoded colour; opacity
    float4 emission : TEXCOORD5;  // linear, times the picture's colour; the normal map's strength
    float4 rect : TEXCOORD6;      // the picture's place in its texture: u, v, width, height
    float4 maps : TEXCOORD7;      // places in the texture table: colour, relief, detail; depth of the parallax (m)
    float4 matter : TEXCOORD8;    // roughness, metalness, facing at which it is gone, 1 / how much more shows it whole
};
struct DecalPixel
{
    float4 clip : SV_Position;
    nointerpolation float4 x : TEXCOORD0;
    nointerpolation float4 y : TEXCOORD1;
    nointerpolation float4 z : TEXCOORD2;
    nointerpolation float4 tint : TEXCOORD3;
    nointerpolation float4 emission : TEXCOORD4;
    nointerpolation float4 rect : TEXCOORD5;
    nointerpolation float4 maps : TEXCOORD6;
    nointerpolation float4 matter : TEXCOORD7;
};

DecalPixel DecalVS(DecalVertex v)
{
    // Each row is a unit axis over its half length: the half axis itself is the row over its squared length.
    float3 a = v.x.xyz/dot(v.x.xyz,v.x.xyz), b = v.y.xyz/dot(v.y.xyz,v.y.xyz), c = v.z.xyz/dot(v.z.xyz,v.z.xyz);
    float3 p = a*(v.corner.x-v.x.w)+b*(v.corner.y-v.y.w)+c*(v.corner.z-v.z.w);
    DecalPixel o;
    o.clip = mul(float4(p,1),DecalClip);
    o.x = v.x; o.y = v.y; o.z = v.z; o.tint = v.tint; o.emission = v.emission; o.rect = v.rect; o.maps = v.maps; o.matter = v.matter;
    return o;
}

struct DecalSurface
{
    float3 position;    // from the eye
    float depth;
    float3 face;        // the surface's own unit normal
    float3 normal;      // bent by the decal's relief
    float3 albedo;      // display-encoded, tinted
    float3 emission;    // linear
    float coverage;
    float roughness, metalness, occlusion;
};

// The surface behind the pixel, before anything is known of the decal: for lights that need derivatives of the place.
float3 DecalPlace(DecalPixel v, out float depth)
{
    int2 pixel = (int2)v.clip.xy;
    depth = DecalDepths.Load(int3(pixel,0)).a;
    return FromEye((pixel+.5)*RayScreen.xy,depth);
}

// False where the decal does not lie on the surface: outside its box, or turned too far from it.
bool DecalAt(DecalPixel v, Sampler2D colour, Sampler2D relief, Sampler2D detail, out DecalSurface s)
{
    s = (DecalSurface)0;
    int2 pixel = (int2)v.clip.xy;
    float depth;
    float3 p = DecalPlace(v,depth);
    if (depth > NoSurfaceDepth) return false;
    float3 q = float3(dot(v.x.xyz,p)+v.x.w,dot(v.y.xyz,p)+v.y.w,dot(v.z.xyz,p)+v.z.w);
    if (any(abs(q) > 1)) return false;
    float3 n = FacingAt(DecalDepths,pixel,p,depth);
    float3 across = v.x.xyz*(.5*v.rect.z), along = v.y.xyz*(-.5*v.rect.w);
    float facing = dot(n,v.z.xyz)*rsqrt(dot(v.z.xyz,v.z.xyz));
    float whole = saturate((facing-v.matter.z)*v.matter.w);
    if (whole <= 0) return false;
    // (the ends of the box go out gently, so a surface that dips past one is not cut off)
    whole *= saturate((1-abs(q.z))*8);

    // How the picture runs from this pixel to the next: along the plane of the surface, so a silhouette behind does not blur it.
    float2 uv = v.rect.xy+(q.xy*float2(.5,-.5)+.5)*v.rect.zw, screen = (pixel+.5)*RayScreen.xy;
    float plane = dot(n,p);
    float3 rx = RayThrough(screen+float2(RayScreen.x,0)), ry = RayThrough(screen+float2(0,RayScreen.y));
    float3 px = rx*(plane/min(dot(n,rx),-1e-4))-p, py = ry*(plane/min(dot(n,ry),-1e-4))-p;
    MaterialFrame f;
    f.normal = n; f.across = across; f.along = along;
    f.dx = float2(dot(across,px),dot(along,px)); f.dy = float2(dot(across,py),dot(along,py));
    // (a glancing look past the plane's horizon: no more than the whole picture)
    f.dx = clamp(f.dx,-v.rect.zw,v.rect.zw); f.dy = clamp(f.dy,-v.rect.zw,v.rect.zw);

    [branch] if (v.maps.w > 0)
    {
        float2 size; float levels;
        detail.GetDimensions(0,size.x,size.y,levels);
        float reach = v.maps.w*saturate((24-depth)/8);
        if (reach > 0) uv += ParallaxShift(detail,uv,f,-normalize(p),reach,max(size.x,size.y));
        // Past the picture's edge a hole shows the hole's rim no more.
        float2 out01 = (uv-v.rect.xy)/v.rect.zw;
        if (any(out01 < 0) || any(out01 > 1)) return false;
    }
    float4 c = colour.SampleGrad(uv,f.dx,f.dy);
    MaterialTexel t = ReliefOf(relief.SampleGrad(uv,f.dx,f.dy));
    float3 metal = detail.SampleGrad(uv,f.dx,f.dy).rgb;
    s.position = p; s.depth = depth; s.face = n;
    s.normal = BendNormal(f,t.slope,v.emission.w);
    s.albedo = c.rgb*v.tint.rgb;
    s.coverage = c.a*v.tint.a*whole;
    s.emission = v.emission.rgb*c.rgb;
    s.roughness = saturate(t.roughness*v.matter.x);
    s.metalness = saturate(metal.r*v.matter.y);
    s.occlusion = t.occlusion;
    return s.coverage > .002;
}
#endif
