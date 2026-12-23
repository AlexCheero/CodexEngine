#ifndef CODEX_LOCAL_HIGHLIGHTS
#define CODEX_LOCAL_HIGHLIGHTS
// The highlight a local light leaves on a glossy surface: GGX with Schlick's Fresnel, for use inside the loop of
// LocalLights.inc.slang. No texture reads; what does not change from light to light is worked out once a pixel.
//
//     LocalGloss gloss = LocalGlossOf(normal, face, toEye, roughness, reflectance);
//     LOCAL_LIGHTS_BEGIN(position, 0)
//         if (gloss.share > 0) shine += light.radiance * LocalHighlight(gloss, light);   // times the light's shadow
//     LOCAL_LIGHTS_END
//     colour += LocalShoulder(shine);
#include "LocalLights.inc.slang"

struct LocalGloss
{
    float3 normal, face, toEye;   // the shading normal, the mesh's own (a bump facing a light behind the wall stays dark), to the eye
    float3 reflectance;           // at normal incidence: about .04 grey, a metal's own colour
    float alpha, k, eye;          // roughness squared; the visibility term's factor and its eye half
    float share;                  // 0 for a surface too rough to show a highlight: skip it
};

// Lamps have a size: a mirror shows a disc, not a point, and a point would flicker from pixel to pixel.
static const float LocalSourceRadius = .12, LocalSharpest = .02;

LocalGloss LocalGlossOf(float3 normal, float3 face, float3 toEye, float roughness, float3 reflectance)
{
    LocalGloss g;
    g.normal = normal; g.face = face; g.toEye = toEye; g.reflectance = reflectance;
    g.alpha = max(roughness * roughness, LocalSharpest);
    g.k = (roughness + 1) * (roughness + 1) * .125;
    float nv = abs(dot(normal, toEye)) + 1e-3;
    g.eye = nv * (1 - g.k) + g.k;
    // Rough stone and cloth spread the highlight until nothing is seen of it; metals show it at any roughness.
    float strongest = max(reflectance.r, max(reflectance.g, reflectance.b));
    g.share = max(saturate((.92 - roughness) * 8), saturate((strongest - .1) * 5));
    return g;
}

// Multiply by the light's radiance and its shadow. The surface's facing is in it.
float3 LocalHighlight(LocalGloss g, LocalLight light)
{
    float nl = saturate(dot(g.normal, light.toward));
    float3 h = normalize(g.toEye + light.toward);
    float nh = saturate(dot(g.normal, h)), vh = saturate(dot(g.toEye, h));
    // The source's size widens the lobe and dims it by as much, so a lamp close by does not grow brighter for it.
    float wide = min(g.alpha + LocalSourceRadius * .5 / max(light.distance, .1), 1);
    float a2 = wide * wide, d = nh * nh * (a2 - 1) + 1;
    float spread = g.alpha / wide;
    // (no division by pi: a local light's radiance is what a white surface facing it shows, as in LocalDiffuse)
    float lobe = a2 * spread * spread / (d * d);
    float visible = 1 / (4 * (nl * (1 - g.k) + g.k) * g.eye);
    float f = 1 - vh, f2 = f * f;
    float3 fresnel = g.reflectance + (1 - g.reflectance) * (f2 * f2 * f);
    return fresnel * (lobe * visible * nl * g.share * saturate(dot(g.face, light.toward) * 8));
}

// Keeps the hue and eases the brightest off below `most`, so one glint is not a white blot once the picture is bloomed.
float3 LocalShoulder(float3 shine, float most = 12)
{
    return shine / (1 + max(shine.r, max(shine.g, shine.b)) / most);
}
#endif
