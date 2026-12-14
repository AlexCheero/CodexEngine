//! sampler BaseMap address=Wrap
// The renderer's SurfaceSampler supplies the anisotropic filter. A filter listed here would replace it on every pass.
[[vk::binding(16, 0)]] Sampler2D BaseMap;
#define AlbedoSampler BaseMap
float AlphaCutoff;
#include "DirectionalShadows.inc.slang"
#include "ShadowCaster.inc.slang"
#include "AmbientSurface.inc.slang"
LitSurface YardFragment(SurfaceVertex v)
{
    float3 n = normalize(v.normalWS);
    float key = saturate(dot(n,SunDirection)) * SunVisibility(v.positionWS,n);
    float sky = n.y*0.5+0.5;
    float3 ambient = float3(0.38,0.44,0.46) + sky*0.25;
    float3 light = ambient + key*float3(0.44,0.39,0.32);
    float4 surface = tex2D(AlbedoSampler,v.uv)*v.color;
    clip(surface.a-AlphaCutoff);
    float3 baseColor = surface.rgb * light;
    float fog = saturate((length(EyePosition-v.positionWS)-90.0)/540.0);
    return WriteSurface(float4(lerp(baseColor,float3(0.67,0.73,0.71),fog),1),
        surface.rgb*ambient*(1-fog),v.positionWS);
}
