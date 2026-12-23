#include "Legacy.inc.slang"
// A tile of wind waves (CodexEngine.Rendering.WaterWaves): many sine waves that each fit the tile a whole number of times, summed
// for every texel. The map holds their slope (r, g), its square (b) and their height (a). Its smaller levels average them: what
// the square keeps over the averaged slope is how rough the waves too small to see make the water.
static const int Count = 48;
float4 Waves[Count];     // how often it fits the tile (x, z), the slope it gives, its height (m)
float4 Phases[Count/4];

struct ScreenVertex { float4 Position: SV_Position; float2 UV:TEXCOORD0; };
ScreenVertex Project(float4 position:POSITION0, float2 uv:TEXCOORD0) { ScreenVertex v; v.Position=position; v.UV=uv; return v; }
float4 Sum(ScreenVertex v): SV_Target0 {
    float2 slope = 0; float height = 0;
    [loop] for (int i=0; i<Count; i++) {
        float4 w = Waves[i];
        float s, c;
        sincos(6.2831853*dot(w.xy,v.UV)-Phases[i>>2][i&3],s,c);
        slope += normalize(w.xy)*(w.z*c);
        height += w.w*s;
    }
    return float4(slope,dot(slope,slope),height);
}
//! technique Sum
//!   pass P0 vertex=Project fragment=Sum
