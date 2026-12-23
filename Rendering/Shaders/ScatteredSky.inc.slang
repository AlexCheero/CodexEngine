#ifndef CODEX_SCATTERED_SKY
#define CODEX_SCATTERED_SKY
// The clear sky's radiance along a look, one read of the map CodexEngine.Rendering.ScatteredSky draws. Define
// SCATTERED_SKY_SAMPLER as the binding for the map first.
//! sampler ScatteredSkyMap filter=LinearMipPoint address=Clamp
[[vk::binding(SCATTERED_SKY_SAMPLER, 0)]] Sampler2D ScatteredSkyMap;
float4 ScatteredSkySun;   // the sun's direction over the ground (x, z), what the radiance is multiplied by (0: no map is bound)
float3 ScatteredSkyAt(float3 dir)
{
    float flat = max(length(dir.xz), 1e-4);
    float2 uv = float2(sqrt(saturate(.5 - .5 * dot(dir.xz, ScatteredSkySun.xy) / flat)), sqrt(saturate(dir.y)));
    return ScatteredSkyMap.SampleLevel(uv, 0).rgb * ScatteredSkySun.z;
}
#endif
