#include "Legacy.inc.slang"
//! sampler Sprite filter=Linear address=Clamp
// Unlit textured, vertex-coloured sprites authored for a display-encoded target, drawn into a linear HDR target:
// the product texture*colour is decoded from sRGB so blending happens on linear values.
#include "Lighting.inc.slang"
float4x4 WorldViewProjection;
// Linear multiplier after decoding: HDR sprites stored as sRGB(linear/scale) are drawn with Gain=scale.
float Gain;
[[vk::binding(16, 0)]] Sampler2D Sprite;
#define SpriteSampler Sprite
struct SpriteVertex { float4 position: SV_Position; float4 color:COLOR0; float2 uv:TEXCOORD0; };
SpriteVertex Project(float4 position:POSITION0, float4 color:COLOR0, float2 uv:TEXCOORD0) {
    SpriteVertex v; v.position=mul(position,WorldViewProjection); v.color=color; v.uv=uv; return v;
}
float4 Shade(SpriteVertex v): SV_Target0 { float4 c=tex2D(SpriteSampler,v.uv)*v.color; return float4(SrgbToLinear(c.rgb)*Gain,c.a); }
//! technique SrgbSprite
//!   pass P0 vertex=Project fragment=Shade
