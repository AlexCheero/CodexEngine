#include "Legacy.inc.slang"
// Decals under the stock frame's light (Lit.frag.inc.slang's sun, sky and local lights, with highlights for the glossy ones).
#define DECAL_DEPTH_SAMPLER 16
#define DECAL_TABLE
#include "Decals.inc.slang"
#include "StockLight.inc.slang"
//! sampler DecalColour filter=Anisotropic address=Clamp anisotropy=8
//! sampler DecalRelief filter=Anisotropic address=Clamp anisotropy=8
//! sampler DecalDetail filter=Anisotropic address=Clamp anisotropy=8
[[vk::binding(19, 0)]] Sampler2D DecalColour;
[[vk::binding(20, 0)]] Sampler2D DecalRelief;
[[vk::binding(22, 0)]] Sampler2D DecalDetail;
float3 DecalEye;   // where the eye is in the world

float4 Shade(DecalPixel v, Sampler2D colour, Sampler2D relief, Sampler2D detail)
{
    // The sun's shadow takes derivatives of the place, so it comes before anything is thrown away.
    float depth;
    float3 rel = DecalPlace(v,depth), world = rel+DecalEye;
    float3 outward = normalize(v.z.xyz);
    float sun = SunVisibility(world,outward);
    DecalSurface s;
    if (!DecalAt(v,colour,relief,detail,s)) discard;
    float3 lit = StockShade(world,-normalize(rel),s.normal,s.face,SrgbToLinear(s.albedo),s.roughness,s.metalness,sun,
        s.occlusion*StockOcclusion((v.clip.xy)*RayScreen.xy));
    return float4(lit+s.emission,1)*s.coverage;
}
float4 FromTable(DecalPixel v) : SV_Target0 { return Shade(v,DecalTable(v.maps.x),DecalTable(v.maps.y),DecalTable(v.maps.z)); }
float4 FromSamplers(DecalPixel v) : SV_Target0 { return Shade(v,DecalColour,DecalRelief,DecalDetail); }

//! technique DecalTable
//!   pass P0 vertex=DecalVS fragment=FromTable
//! technique DecalBound
//!   pass P0 vertex=DecalVS fragment=FromSamplers
