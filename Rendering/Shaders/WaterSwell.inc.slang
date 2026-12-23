#ifndef CODEX_WATER_SWELL
#define CODEX_WATER_SWELL
// The long waves of a water surface (CodexEngine.Waters.WaterSwell, which works out the same on the CPU for what floats): WaterRenderer.BindSwell
// sets them with their phases at the place `at` is reckoned from.
float4 SwellWaves[8];    // the way (x, z), radians a metre, height
float4 SwellPhases[2];
float2 SwellSum;         // how many, choppiness

struct Swell
{
    float3 moved;        // from the still place: x, height, z
    float2 lean;         // the slope along x and z, before it is divided by `up`
    float up;            // 1 on level water, lower on a crest, higher in a trough
    float spread;        // the mean square of the slopes left out
};
// `cell`: how fine the waves can be shown there (m): shorter ones go flat, and their slope is counted in `spread`.
Swell SwellAt(float2 at, float cell)
{
    Swell w;
    w.moved = 0; w.lean = 0; w.up = 1; w.spread = 0;
    [unroll] for (int i = 0; i < 8; i++)
    {
        float4 one = SwellWaves[i];
        if (i >= (int)SwellSum.x) continue;
        float shown = saturate(6.2831853/(one.z*max(cell,1e-4)*3)-1), s, c;
        sincos(one.z*dot(one.xy,at)+SwellPhases[i>>2][i&3],s,c);
        float height = one.w*shown, steep = one.z*height, all = one.z*one.w;
        w.moved += float3(one.x*SwellSum.y*height*c,height*s,one.y*SwellSum.y*height*c);
        w.lean += one.xy*(steep*c);
        w.up -= SwellSum.y*steep*s;
        w.spread += .5*(all*all-steep*steep);
    }
    return w;
}
#endif
