#include "Legacy.inc.slang"
//! sampler Luma filter=Linear address=Clamp
//! sampler Blue filter=Linear address=Clamp
//! sampler Red filter=Linear address=Clamp
// A film's picture from its three planes (VideoPlayer): BT.601 with brightness from 16 to 235, as MPEG-1 has it.
float2 Used, Half;
[[vk::binding(16, 0)]] Sampler2D Luma;
[[vk::binding(17, 0)]] Sampler2D Blue;
[[vk::binding(18, 0)]] Sampler2D Red;
struct ScreenVertex { float4 position: SV_Position; float2 UV: TEXCOORD0; };
ScreenVertex Project(float4 position: POSITION0, float2 uv: TEXCOORD0) { ScreenVertex v; v.position = position; v.UV = uv; return v; }
float4 Shade(ScreenVertex v): SV_Target0 {
    // (not past the last colour that belongs to the picture)
    float2 at = v.UV*Used, c = min(at,Used-Half);
    float y = (tex2Dlod(Luma,float4(at,0,0)).a-16/255.)*1.164384;
    float u = tex2Dlod(Blue,float4(c,0,0)).a-128/255., r = tex2Dlod(Red,float4(c,0,0)).a-128/255.;
    return float4(saturate(float3(y+1.596027*r, y-.391762*u-.812968*r, y+2.017232*u)),1);
}
//! technique Video
//!   pass P0 vertex=Project fragment=Shade
