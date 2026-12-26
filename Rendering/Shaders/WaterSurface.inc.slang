#ifndef CODEX_WATER_SURFACE
#define CODEX_WATER_SURFACE
// Wind waves for a water surface, from the tile CodexEngine.Rendering.WaterWaves draws. Define WATER_WAVES_SAMPLER as the binding for
// it first. WaterAt gives how the water leans at a place and how rough the waves finer than a pixel leave it, so far water shows a
// broad path of glitter under the sun instead of shimmering; light it as a surface of WaterRoughness, dimmed by WaterFresnel.
//! sampler WaterWavesMap filter=Anisotropic address=Wrap anisotropy=8
[[vk::binding(WATER_WAVES_SAMPLER, 0)]] Sampler2D WaterWavesMap;
float4 WaterWavesTile;    // 1 / the tile (1/m), the waves' slope (its mean square's root; 0: no map is bound), how far the finer layer has drifted (m)
float4 WaterWavesOrigin;  // where the places given count from, in tiles (WaterWaves.Bind's `origin`; z, w unused)
struct WaterLean
{
    float2 slope;         // rise over run along x and z
    float spread;         // the mean square of the slopes too small to see
    float height;         // of the waves over the still water (m)
};
WaterLean WaterAt(float2 place)
{
    // The tile twice: as it is, and turned and shrunk for the ripples, which also hides that it repeats.
    float4 a = WaterWavesMap.Sample(place * WaterWavesTile.x + WaterWavesOrigin.xy);
    float2 turned = float2(place.x * .819 - place.y * .574, place.x * .574 + place.y * .819) - WaterWavesTile.zw;
    float4 b = WaterWavesMap.Sample(turned * (WaterWavesTile.x * 7.3));
    float each = WaterWavesTile.y * .7071;
    WaterLean w;
    w.slope = (a.xy + float2(b.x * .819 + b.y * .574, b.y * .819 - b.x * .574)) * each;
    w.spread = (max(a.z - dot(a.xy, a.xy), 0) + max(b.z - dot(b.xy, b.xy), 0)) * each * each;
    w.height = a.w * each;
    return w;
}
// The roughness (as GGX takes it, its square the slopes' width) of water whose unseen slopes have this mean square.
float WaterRoughness(float spread) { return pow(max(spread + 4e-5, 0), .25); }
// How much of the sky the water mirrors, looked at `nv` (cosine) off its mean normal: rough water mirrors less at a glancing look,
// where the near sides of its waves are seen (Bruneton's fit).
float WaterFresnel(float nv, float spread)
{
    float s = sqrt(spread);
    return .02 + .98 * pow(1 - saturate(nv), 5 * exp(-2.69 * s)) / (1 + 22.7 * s * sqrt(s));
}
#endif
