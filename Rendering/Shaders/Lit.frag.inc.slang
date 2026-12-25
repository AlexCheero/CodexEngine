// The stock frame's surface (CodexEngine.Rendering.Frame): linear radiance from the sun, the sky and the frame's local
// lights, each with its shadows, for a Lambert surface of the base texture, the vertex colour and the draw's tint.
// Include after Yard.frag.inc.slang, which brings the base map, the sun's shadows and WriteSurface.
#include "Lighting.inc.slang"
#include "LocalShadows.inc.slang"
#include "DitheredFade.inc.slang"
float DitherFade;                         // of the whole draw
float3 SunColor = float3(1,1,1);          // linear
float3 SkyColor = float3(.3,.33,.38);     // linear: the light from all round, strongest from above
float3 Tint = float3(1,1,1);              // multiplies the display-encoded base colour
float Opacity = 1;                        // of the whole draw, LitGlass only
float BlendedSurface;                     // 1 while StaticMeshRenderer draws a surface whose alpha is coverage

struct StockLight { float3 radiance, ambient; };

// Samples with screen-space derivatives: call it before any branch or clip.
StockLight LightStock(SurfaceVertex v, float3 colour)
{
    float3 n = normalize(v.normalWS);
    float3 sun = SunColor*(saturate(dot(n,SunDirection))*SunVisibility(v.positionWS,n));
    float3 albedo = SrgbToLinear(colour*Tint);
    float3 sky = SkyColor*(.7+.3*n.y);
    float3 sum = sky+sun;
    LOCAL_LIGHTS_BEGIN(v.positionWS,0)
        sum += light.radiance*(saturate(dot(n,light.toward))*LocalShadow(light,n));
    LOCAL_LIGHTS_END
    StockLight s;
    s.radiance = albedo*sum;
    s.ambient = albedo*sky;
    return s;
}

LitSurface LitFragment(SurfaceVertex v)
{
    float4 surface = tex2D(AlbedoSampler,v.uv)*v.color;
    StockLight s = LightStock(v,surface.rgb);
    clip(surface.a-AlphaCutoff);
    DitheredFade(DitherFade,v.clip.xy);
    // The scene's alpha tells sky (1) from surface, as PostProcessing.Shafts asks.
    float depth = max(mul(float4(v.positionWS,1),ViewProjection).w,0);
    return WriteSurface(float4(s.radiance,depth/(32+depth)),s.ambient,v.positionWS);
}

// Premultiplied, for StaticMeshRenderer.DrawBlended.
float4 LitGlass(SurfaceVertex v) : SV_Target0
{
    float4 surface = tex2D(AlbedoSampler,v.uv)*v.color;
    StockLight s = LightStock(v,surface.rgb);
    clip(surface.a-AlphaCutoff);
    DitheredFade(DitherFade,v.clip.xy);
    float alpha = Opacity*lerp(1,saturate(surface.a),BlendedSurface);
    return float4(s.radiance*alpha,alpha);
}
