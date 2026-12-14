#include "Legacy.inc.slang"
//! sampler Cross filter=Linear address=Clamp
// Horizontal-cross cubemap sky. The gain is a pixel-shader constant so HDR values above 1 survive.
float4x4 WorldViewProjection;
float3 Gain;
float LinearOutput;   // 1: write linear radiance for a linear scene target
[[vk::binding(16, 0)]] Sampler2D Cross;
#define CrossSampler Cross
struct SkyVertex { float4 position: SV_Position; float2 uv:TEXCOORD0; };
SkyVertex Project(float4 position:POSITION0, float2 uv:TEXCOORD0) { SkyVertex v; v.position=mul(position,WorldViewProjection); v.uv=uv; return v; }
float3 Decode(float3 c) { c=max(c,0); return c<=.04045?c/12.92:pow((c+.055)/1.055,2.4); }
float4 Sky(SkyVertex v): SV_Target0 { float3 c=tex2D(CrossSampler,v.uv).rgb*Gain; return float4(lerp(c,Decode(c),LinearOutput),1); }
//! technique CrossCubeSky
//!   pass P0 vertex=Project fragment=Sky
