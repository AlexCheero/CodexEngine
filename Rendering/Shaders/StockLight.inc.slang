#ifndef CODEX_STOCK_LIGHT
#define CODEX_STOCK_LIGHT
// The stock frame's light for surfaces that are not meshes of Surface.slang (decals, water, particles): the same sun, sky and
// local lights with their shadows, and highlights. FrameContext.BindLight sets all of it. It takes the bindings 17 (the sun's shadow map), 18 (occlusion)
// and 21 (the local lights' atlas).
#include "DirectionalShadows.inc.slang"
#include "Lighting.inc.slang"
#include "LocalShadows.inc.slang"
#include "LocalHighlights.inc.slang"
#include "Brdf.inc.slang"
float3 SunColor = float3(1,1,1);          // linear
float3 SkyColor = float3(.3,.33,.38);     // linear: the light from all round, strongest from above
//! sampler OcclusionMask filter=Linear address=Clamp
[[vk::binding(18, 0)]] Sampler2D OcclusionMask;
float OcclusionShare;                     // 1 when the frame has occlusion

// How much of the sky's light reaches an opaque surface at that place of the picture.
float StockOcclusion(float2 uv) { return OcclusionShare > 0 ? 1-OcclusionMask.SampleLevel(uv,0).r : 1; }

float3 StockSky(float3 n) { return SkyColor*(.7+.3*n.y); }

// `sun`: SunVisibility at the place, which takes derivatives and so is the caller's. `open`: how much of the sky's light arrives.
float3 StockShade(float3 position, float3 toEye, float3 n, float3 face, float3 albedo, float roughness, float metalness, float sun, float open)
{
    Brdf b = BrdfMetallic(albedo,metalness,1-roughness);
    // (a dull surface as Lit.frag.inc.slang lights it: all of its colour, no dielectric share taken out)
    float3 diffuse = albedo*(1-metalness);
    float key = saturate(dot(n,SunDirection))*saturate(dot(face,SunDirection)*8)*sun;
    float3 sum = diffuse*(StockSky(n)*open+SunColor*key)+b.specular*StockSky(reflect(-toEye,n))*(open*lerp(1-roughness,1-.5*roughness,metalness));
    LocalGloss gloss = LocalGlossOf(n,face,toEye,roughness,b.specular);
    if (gloss.share > 0 && key > 0) sum += b.specular*SunColor*(min(SpecularTerm(b,n,SunDirection,toEye),64)*key*gloss.share);
    float3 shine = 0;
    LOCAL_LIGHTS_BEGIN(position,0)
        float3 arrives = light.radiance*LocalShadow(light,face);
        sum += diffuse*arrives*saturate(dot(n,light.toward));
        if (gloss.share > 0) shine += arrives*LocalHighlight(gloss,light);
    LOCAL_LIGHTS_END
    return sum+LocalShoulder(shine);
}
#endif
