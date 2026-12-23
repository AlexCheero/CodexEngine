#include "Legacy.inc.slang"
// Particles in the stock frame's light, for its linear scene (Particles.slang moves them). Alpha ones take the sun with its
// shadows, the sky and the local lights as far as their emitter is Lit; soft ones go out before what they cut into.
#include "StockLight.inc.slang"
#include "ColorSpace.inc.slang"
float4x4 ViewProjection;
float3 EyePosition;
[[vk::binding(0, 1)]] Sampler2D ParticleTextures[];
#define PARTICLE_TABLE ParticleTextures
#define PARTICLE_TRAILS
#include "ParticleCard.inc.slang"
//! sampler SceneDepths filter=Point address=Clamp
[[vk::binding(16, 0)]] Sampler2D SceneDepths;
float SceneDepthShare;   // 1 when there is one

float SoftAt(ParticleLit v) { return SceneDepthShare > 0 ? ParticleSoft(v,SceneDepths.Load(int3((int2)v.clip.xy,0)).a) : 1; }

float4 Surface(ParticleLit v, float4 picture)
{
    float3 at = v.at.xyz, toEye = normalize(EyePosition-at);
    float sun = SunVisibility(at,float3(0,1,0)), cover = picture.a*SoftAt(v);
    if (cover < .003) discard;
    float3 arrives = 1;
    [branch] if (v.lit > 0)
    {
        // Lit through and through: wrapped round the ball it stands for, and by the sun behind it too.
        float3 n = ParticleFacing(v,toEye);
        arrives = StockSky(n)+SunColor*(sun*(dot(n,SunDirection)*.35+.65)*.8);
        LOCAL_LIGHTS_BEGIN(at,0)
            arrives += light.radiance*LocalShadow(light,light.toward)*(dot(n,light.toward)*.35+.65);
        LOCAL_LIGHTS_END
        arrives = lerp(float3(1,1,1),arrives,v.lit);
    }
    return float4(Linear(picture.rgb)*arrives*v.at.w,cover);
}
float4 SurfacePS(ParticleLit v) : SV_Target0 { return Surface(v,float4(v.color.rgb,v.color.a*ParticleCover(v))); }
float4 SurfacePagesPS(ParticleLit v) : SV_Target0 { return Surface(v,ParticlePictured(v)); }
float4 GlowPS(ParticleLit v) : SV_Target0 { return float4(ParticleGlow(v,Linear(v.color.rgb))*SoftAt(v),1); }
float4 GlowPagesPS(ParticleLit v) : SV_Target0
{
    float4 picture = ParticlePictured(v);
    return float4(ParticleGlowPictured(v,picture,Linear(picture.rgb))*SoftAt(v),1);
}

//! technique Surface
//!   pass P0 vertex=ParticleVS fragment=SurfacePS
//! technique SurfacePages
//!   pass P0 vertex=ParticleVS fragment=SurfacePagesPS
//! technique SurfaceTrail
//!   pass P0 vertex=ParticleTrailVS fragment=SurfacePS
//! technique SurfaceTrailPages
//!   pass P0 vertex=ParticleTrailVS fragment=SurfacePagesPS
//! technique Glow
//!   pass P0 vertex=ParticleVS fragment=GlowPS
//! technique GlowPages
//!   pass P0 vertex=ParticleVS fragment=GlowPagesPS
//! technique GlowTrail
//!   pass P0 vertex=ParticleTrailVS fragment=GlowPS
//! technique GlowTrailPages
//!   pass P0 vertex=ParticleTrailVS fragment=GlowPagesPS
