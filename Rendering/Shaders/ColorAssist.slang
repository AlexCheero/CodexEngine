#include "Legacy.inc.slang"
//! sampler Picture filter=Point address=Clamp
// The finished picture, interface and all, with its colours moved for eyes that miss a kind of cone (Runtime/Accessibility), and its contrast.
#include "Lighting.inc.slang"
float3 ToRed, ToGreen, ToBlue;
float Contrast;
[[vk::binding(16, 0)]] Sampler2D Picture;
struct ScreenVertex { float4 position: SV_Position; float2 UV: TEXCOORD0; };
ScreenVertex Project(float4 position: POSITION0, float2 uv: TEXCOORD0) { ScreenVertex v; v.position = position; v.UV = uv; return v; }
float4 Shade(ScreenVertex v): SV_Target0 {
    float3 c = SrgbToLinear(tex2Dlod(Picture,float4(v.UV,0,0)).rgb);
    c = LinearToSrgb(saturate(float3(dot(c,ToRed),dot(c,ToGreen),dot(c,ToBlue))));
    return float4(saturate((c-.5)*Contrast+.5),1);
}
//! technique ColorAssist
//!   pass P0 vertex=Project fragment=Shade
