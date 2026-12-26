//! sampler CloudMap filter=Linear address=Wrap
#ifndef CODEX_VOLUMETRIC_CLOUDS
#define CODEX_VOLUMETRIC_CLOUDS
// A layer of cloud to look up at, fly into and look down on, and its shadow on the ground. CodexEngine.Rendering.VolumetricClouds
// bakes the noise and binds all this; the game's effect holds the two passes, as only it knows its sky and haze.
//
// A slab CloudSlab.y thick from CloudSlab.x up, its density from a tiling noise map (r large shapes, g medium, b and a fine
// detail) and a height profile (a flat base, tops rounded and as high as the column is dense), marched along the view ray
// with two looks toward the light. Round the eye the cloud thins to nothing within CloudSlab.z (flat noise seen close up is
// a smear), except as far as the eye is inside the slab (CloudSlab.w): then the near cloud stays and closes round it as murk.
// It takes one pixel sampler: 14, or the one CLOUD_SAMPLER names (as a binding: 16 more) before this file.
#ifndef CLOUD_SAMPLER
#define CLOUD_SAMPLER 30
#endif
[[vk::binding(CLOUD_SAMPLER, 0)]] Sampler2D CloudMap;
float4 CloudSlab;    // x base height (m), y thickness (m; 0: no clouds), z the clear bubble round the eye (m), w how far in the slab the eye is (0..1)
float4 CloudShape;   // x the shapes' tile (m), y the detail's tile (m), z extinction per metre, w where the march starts (m)
float4 CloudCover;   // x, y the drift (m), z how much of the sky is covered, w how thick the sky is (0..1)
float4 CloudOrigin;  // where the places given count from: within the shapes' tile (x, y) and within the detail's (z, w), metres
float4 CloudShade;   // the shadow: x how dark (0: none), y the height of the slab's middle (m)

float CloudDensity(float3 p, float lod)
{
    float h = saturate((p.y - CloudSlab.x) / CloudSlab.y);
    float4 big = CloudMap.SampleLevel((p.xz + CloudOrigin.xy + CloudCover.xy) / CloudShape.x, lod);
    // The gaps close only as the cover nears full (through a slab's depth even a thin haze everywhere would read as a
    // closed deck from above).
    float column = saturate((big.r * .7 + big.g * .3 - (1 - CloudCover.z) * .62 - .18) * (2.2 + 3 * CloudCover.w));
    column = max(column, saturate((CloudCover.z - .78) * 4.5) * .85);
    // A flat base, a top as high as the column is dense (higher in a thick sky).
    float top = column * (.5 + .5 * CloudCover.w);
    float profile = saturate(h * 10) * saturate((top - h) * 5);
    // Eroded by the fine noise, sheared with height so it does not look extruded.
    float4 fine = CloudMap.SampleLevel((p.xz + CloudOrigin.zw + CloudCover.xy * 1.3 + p.y * float2(.6, .35)) / CloudShape.y, lod);
    return saturate(profile * 1.5 - (fine.b * .6 + fine.a * .4) * (.6 - .3 * h));
}

struct CloudLight
{
    float3 toSun, sun;     // to the sun or the moon, and its light
    float3 under, over;    // the sky's light on the slab's underside and on its top
    float3 flash;          // added everywhere (lightning)
};
interface ICloudySky
{
    float3 Behind(float3 dir);                        // the open sky, which far cloud fades into
    float3 Hazed(float3 colour, float3 position);     // the colour seen from the eye through the haze
}

static const int CloudSteps = 20;
// Along the unit vector dir: linear radiance times the cover, and the cover (blend One, InverseSourceAlpha). `pixel` scatters the
// steps, the same every frame. `start`: metres to where the march began, for CloudDepth.
float4 CloudMarch<S : ICloudySky>(S sky, CloudLight light, float3 eye, float3 dir, float2 pixel, out float start)
{
    float base = CloudSlab.x, topY = CloudSlab.x + CloudSlab.y;
    float dy = abs(dir.y) < 1e-4 ? 1e-4 : dir.y;
    float ta = (base - eye.y) / dy, tb = (topY - eye.y) / dy;
    float t0 = max(max(min(ta, tb), 0), CloudShape.w), t1 = min(max(ta, tb), 22000);
    start = t0;
    float4 result = 0;
    if (t1 > t0)
    {
        float stride = (t1 - t0) / CloudSteps;
        float t = t0 + stride * frac(52.9829189 * frac(dot(pixel, float2(.06711056, .00583715))));
        // The texture's level: a step or a pixel's footprint over the shapes' texels, whichever is larger.
        float lod = clamp(log2(max(stride, t0 * .002) / (CloudShape.x / 256)), 0, 7);
        float lodFine = clamp(log2(max(stride, t0 * .002) / (CloudShape.y / 256)), 0, 7);
        float mu = dot(dir, light.toSun);
        // Forward scattering (the silver edge toward the sun) and a little back.
        float g1 = .55, g2 = -.25;
        float phase = .7 * (1 - g1 * g1) / pow(max(1 + g1 * g1 - 2 * g1 * mu, 1e-3), 1.5) + .3 * (1 - g2 * g2) / pow(max(1 + g2 * g2 - 2 * g2 * mu, 1e-3), 1.5);
        phase *= 1 / (4 * 3.14159);
        float sigma = CloudShape.z, T = 1, along = 0, taken = 0;
        float3 sum = 0;
        for (int i = 0; i < CloudSteps; i++)
        {
            float3 p = eye + dir * t;
            // (one level for both reads of a sample)
            float d = CloudDensity(p, min(lod, lodFine));
            d *= lerp(CloudSlab.w, 1, smoothstep(CloudSlab.z * .35, CloudSlab.z, t));
            if (d > .002)
            {
                float h = saturate((p.y - base) / CloudSlab.y);
                float l = CloudDensity(p + light.toSun * 70, lod) * 70 + CloudDensity(p + light.toSun * 260, lod + 1) * 190;
                // Beer toward the light, with a softer second term for the light scattered on through the cloud, and
                // a little of the powder's darkening where the cloud is thin.
                float through = max(exp(-sigma * l), .45 * exp(-sigma * .25 * l)) * lerp(1, 1 - exp(-sigma * d * 300), .5);
                float3 lit = light.sun * through * phase * 12 + lerp(light.under, light.over, h) + light.flash;
                float a = exp(-sigma * d * stride);
                sum += T * (1 - a) * lit;
                along += T * (1 - a) * t; taken += T * (1 - a);
                T *= a;
                if (T < .015) break;
            }
            t += stride;
        }
        float alpha = 1 - T;
        if (alpha > .001)
        {
            float far = along / max(taken, 1e-4);
            float3 colour = sum / alpha;
            // Far cloud fades into the sky behind it, the horizon's to nothing.
            colour = lerp(colour, sky.Behind(dir), smoothstep(3000, 20000, far) * .8);
            colour = sky.Hazed(colour, eye + dir * far);
            alpha *= 1 - smoothstep(14000, 21000, far);
            result = float4(colour * alpha, alpha);
        }
    }
    return result;
}
// The depth to write in the near pass: what is nearer than the march's start hides the cloud, a ground under the deck is covered.
float CloudDepth(float3 eye, float3 dir, float start, float4x4 viewProjection)
{
    float4 clip = mul(float4(eye + dir * start, 1), viewProjection);
    return min(clip.z / clip.w, .999999);
}

// How much of the sun's light passes the deck on its way to p: patches a few streets wide, broken up by the fine noise. The gaps
// give back some of what the shadows take, as the sun's light is meant to be the whole sky's average already.
float SunThroughClouds(float3 p, float3 toSun)
{
    [branch] if (CloudShade.x <= 0) return 1;
    float2 at = p.xz + toSun.xz * ((CloudShade.y - p.y) / max(toSun.y, .15));
    float4 big = CloudMap.SampleLevel((at + CloudOrigin.xy + CloudCover.xy) / CloudShape.x, 0);
    float4 fine = CloudMap.SampleLevel((at + CloudOrigin.zw + CloudCover.xy * 1.3) / CloudShape.y, 1);
    float column = big.r * .5 + big.g * .2 + fine.r * .55 + fine.b * .1 - (1 - CloudCover.z) * .62 - .46;
    return lerp(1 + .4 * CloudShade.x * saturate(CloudCover.z * 2), 1 - CloudShade.x, smoothstep(-.04, .16, column));
}
// The same for the air itself, where it is asked at every step of a ray (ILitAir.LightAt of VolumetricLight.inc.slang): one read, softer patches.
float SunThroughCloudsInAir(float3 p, float3 toSun)
{
    [branch] if (CloudShade.x <= 0) return 1;
    float2 at = p.xz + toSun.xz * ((CloudShade.y - p.y) / max(toSun.y, .15));
    float4 big = CloudMap.SampleLevel((at + CloudOrigin.xy + CloudCover.xy) / CloudShape.x, 1);
    // (the fine noise's share is its mean)
    float column = big.r * .5 + big.g * .2 + .325 - (1 - CloudCover.z) * .62 - .46;
    return lerp(1 + .4 * CloudShade.x * saturate(CloudCover.z * 2), 1 - CloudShade.x, smoothstep(-.1, .2, column));
}
// The clouds a mirror shows, looked at once in the middle of the slab instead of marched through: for the sky of a reflected ray, of a reflection cube or
// of water. `dir` a unit vector from `from`, under the slab; linear radiance times the cover, and the cover: sky * (1 - c.a) + c.rgb.
float4 CloudsMirrored(CloudLight light, float3 from, float3 dir)
{
    float middle = CloudSlab.x + CloudSlab.y * .35;
    [branch] if (CloudSlab.y <= 0 || dir.y <= .01 || from.y >= middle) return 0;
    float t = (middle - from.y) / dir.y;
    float3 p = from + dir * t;
    float d = CloudDensity(p, clamp(log2(t * .004 / (CloudShape.x / 256)), 1, 6));
    float mu = dot(dir, light.toSun), g = .55, sigma = CloudShape.z;
    float phase = (.7 * (1 - g * g) / pow(max(1 + g * g - 2 * g * mu, 1e-3), 1.5) + .3) / 12.566371;
    float cover = 1 - exp(-sigma * d * CloudSlab.y * .5 / max(dir.y, .2));
    float through = max(exp(-sigma * d * 260), .45 * exp(-sigma * d * 65));
    float3 lit = light.sun * (through * phase * 12) + lerp(light.under, light.over, .35) + light.flash;
    // (what is far goes into the sky, as the march's does)
    cover *= 1 - smoothstep(6000, 18000, t);
    return float4(lit * cover, cover);
}
#endif
