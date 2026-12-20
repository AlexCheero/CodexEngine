#include "Legacy.inc.slang"
// The ground (CodexEngine.Rendering.TerrainRenderer): up to four materials a tile, blended by weights kept with the heights, under
// the light of LitSurface.inc.slang. A layer of the terrain can be laid over it as colours.
#define LOCAL_SHADOWS
#include "LitSurface.inc.slang"

//! sampler Albedo0 address=Wrap
//! sampler Albedo1 address=Wrap
//! sampler Albedo2 address=Wrap
//! sampler Albedo3 address=Wrap
//! sampler Normal0 address=Wrap
//! sampler Normal1 address=Wrap
//! sampler Normal2 address=Wrap
//! sampler Normal3 address=Wrap
//! sampler Overlay filter=Point address=Clamp
[[vk::binding(16, 0)]] Sampler2D Albedo0;
[[vk::binding(22, 0)]] Sampler2D Albedo1;
[[vk::binding(23, 0)]] Sampler2D Albedo2;
[[vk::binding(24, 0)]] Sampler2D Albedo3;
[[vk::binding(25, 0)]] Sampler2D Normal0;
[[vk::binding(26, 0)]] Sampler2D Normal1;
[[vk::binding(27, 0)]] Sampler2D Normal2;
[[vk::binding(28, 0)]] Sampler2D Normal3;
[[vk::binding(20, 0)]] Sampler2D Overlay;

float4x4 ViewProjection;
#include "AmbientSurface.inc.slang"
float3 TileOrigin;           // the tile's corner with the lowest x and z, in the world
float4 MaterialPlaces[4];    // repeats a metre, then where in its repeat the tile begins (u, v)
float OverlayScale;          // 1 / the tile's side; 0 for no overlay

struct GroundVertex
{
    float4 position : POSITION0;   // from the tile's corner
    float4 normal : NORMAL0;
    float4 weights : COLOR0;
};
struct Ground
{
    float4 clip : SV_Position;
    float3 place : TEXCOORD0;      // from the tile's corner
    float3 normal : TEXCOORD1;
    float4 weights : COLOR0;
};

Ground GroundVertexStage(GroundVertex v)
{
    Ground o;
    o.place = v.position.xyz;
    o.clip = mul(float4(v.position.xyz+TileOrigin,1),ViewProjection);
    o.normal = v.normal.xyz;
    o.weights = v.weights;
    return o;
}

LitSurface GroundFragment(Ground v)
{
    float4 w = v.weights/max(dot(v.weights,1),.001);
    float2 at = v.place.xz;
    float2 a = at*MaterialPlaces[0].x+MaterialPlaces[0].yz, b = at*MaterialPlaces[1].x+MaterialPlaces[1].yz;
    float2 c = at*MaterialPlaces[2].x+MaterialPlaces[2].yz, d = at*MaterialPlaces[3].x+MaterialPlaces[3].yz;
    float3 colour = tex2D(Albedo0,a).rgb*w.x+tex2D(Albedo1,b).rgb*w.y+tex2D(Albedo2,c).rgb*w.z+tex2D(Albedo3,d).rgb*w.w;
    float3 relief = tex2D(Normal0,a).rgb*w.x+tex2D(Normal1,b).rgb*w.y+tex2D(Normal2,c).rgb*w.z+tex2D(Normal3,d).rgb*w.w;
    relief = relief*2-1;
    // The textures lie with u along x and v along z, the normal maps' green against v.
    float3 n = normalize(v.normal);
    float3 t = normalize(float3(n.y,-n.x,0)), s = cross(t,n);
    n = normalize(t*relief.x-s*relief.y+n*max(relief.z,.01));
    float4 over = tex2D(Overlay,at*OverlayScale);
    if (OverlayScale > 0) colour = lerp(colour,over.rgb,over.a);

    float3 world = v.place+TileOrigin, fromEye = world-Eye;
    SurfaceLight light = GatherLight(fromEye,n,colour,float2(.5,.5),1,0,1);
    float depth = max(mul(float4(world,1),ViewProjection).w,0);
    ShadedSurface shaded = ShadeSurface(light,fromEye,n,depth,1);
    // (the scene's alpha tells sky from surface, as in Lit.frag.inc.slang)
    return WriteSurface(float4(shaded.colour,depth/(32+depth)),shaded.ambient,world);
}

struct GroundCaster { float4 clip : SV_Position; float depth : TEXCOORD0; };
GroundCaster CasterVertexStage(GroundVertex v)
{
    GroundCaster o;
    o.clip = mul(float4(v.position.xyz+TileOrigin,1),ViewProjection);
    o.depth = o.clip.z;
    return o;
}
float4 CasterFragment(GroundCaster v) : SV_Target0 { return v.depth; }

//! technique TerrainLit
//!   pass P0 vertex=GroundVertexStage fragment=GroundFragment

//! technique TerrainShadow
//!   pass P0 vertex=CasterVertexStage fragment=CasterFragment
