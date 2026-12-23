#include "Legacy.inc.slang"
// The stock frame's water (CodexEngine.Rendering.WaterRenderer): a mesh round the eye moved by the swell, leaned by the wind's
// waves, that mirrors the scene and the sky, bends and dims what lies under it, and foams on crests and shores. Drawn solid over the
// finished opaque scene, whose picture and depth it reads from a copy (Behind), so it writes its own depth for what follows.
#include "ViewRays.inc.slang"
#include "StockLight.inc.slang"
#include "WaterSwell.inc.slang"
#define WATER_WAVES_SAMPLER 19
#include "WaterSurface.inc.slang"
#define SCATTERED_SKY_SAMPLER 20
#include "ScatteredSky.inc.slang"
#include "TracedReflections.inc.slang"
#include "RainSurface.inc.slang"
//! sampler Behind filter=Linear address=Clamp
//! sampler BehindDepths filter=Point address=Clamp
//! sampler SkyCross filter=Linear address=Clamp
[[vk::binding(16, 0)]] Sampler2D Behind;         // the scene as it was before the water, linear; its eye depth in alpha
[[vk::binding(22, 0)]] Sampler2D BehindDepths;   // the same, unfiltered
[[vk::binding(23, 0)]] Sampler2D SkyCross;
float4x4 WaterClip;      // from places reckoned from the eye to clip space
float4x4 WorldClip;      // from the world, for the traced reflections
float3 WaterEye;         // the eye in the world
float3 ViewRight, ViewUp;
float2 WaterPlace;       // the still surface over the eye's height, segments of the mesh round the eye
float4 WaterRegion;      // the middle from the eye (x, z), half its size; no size: without end
float2 WaterAlong;       // the way the region's x runs
float4 WaterTime;        // seconds (wrapped), rain, 1 when reflections are traced, crest foam
float3 Absorption, Body, Glow;
float4 WaterMore;        // murk, refraction, shore foam's depth, edge
float4 SkyGain;          // what the sky's picture is multiplied by; 0: none, 1: linear, 2: display-encoded after the gain
float2 SkyTurn;          // cosine and sine of its turn

struct WaterVertex
{
    float4 clip : SV_Position;
    float3 place : TEXCOORD0;    // from the eye
    float4 lean : TEXCOORD1;     // the swell's slope, 1 on level water, its height
    float4 more : TEXCOORD2;     // where it stood before it was moved (x, z), the mean square of what the mesh is too coarse for, eye depth
};

WaterVertex WaterVS(float2 ring : POSITION0)   // the angle, and the distance from under the eye
{
    float s, c;
    sincos(ring.x,s,c);
    float2 at = float2(c,s)*ring.y;
    Swell w = SwellAt(at,ring.y*6.2831853/WaterPlace.y);
    WaterVertex o;
    o.place = float3(at.x,WaterPlace.x,at.y)+w.moved;
    o.clip = mul(float4(o.place,1),WaterClip);
    o.lean = float4(w.lean,w.up,w.moved.y);
    o.more = float4(at,w.spread,o.clip.w);
    return o;
}

struct WaterSky : IReflectedWorld
{
    float3 SkyAlong(float3 r, float roughness)
    {
        r.y = max(r.y,.004);
        r = normalize(r);
        if (SkyGain.w > 0)
        {
            float3 c = SkyCross.SampleLevel(CrossCubeUV(r,SkyTurn),roughness*4).rgb*SkyGain.rgb;
            return SkyGain.w > 1.5 ? SrgbToLinear(c) : c;
        }
        return ScatteredSkySun.z > 0 ? ScatteredSkyAt(r) : SkyGain.rgb;
    }
    float4 FarOff(float3 position, float3 r) { return 0; }
};

float ValueNoise(float2 p)
{
    float2 home = floor(p), f = p-home;
    f = f*f*(3-2*f);
    int2 c = int2(home);
    float a = RainHash(int3(c,3)).x, b = RainHash(int3(c+int2(1,0),3)).x, d = RainHash(int3(c+int2(0,1),3)).x, e = RainHash(int3(c+int2(1,1),3)).x;
    return lerp(lerp(a,b,f.x),lerp(d,e,f.x),f.y);
}
// Torn foam: streaks between bubbles, 0 to 1, which way it drifts being the wind's affair.
float FoamPattern(float2 p, float seconds)
{
    float broad = ValueNoise(p*.55+seconds*.05), fine = ValueNoise(float2(p.x*.8-p.y*.6,p.x*.6+p.y*.8)*3.1-seconds*.11);
    float cells = 1-abs(ValueNoise(p*1.7+broad*2+seconds*.07)*2-1);
    return saturate(broad*.35+fine*.25+cells*cells*.55);
}

struct WaterPixel { float4 scene : SV_Target0; float4 ambientDepth : SV_Target1; float number : SV_Target2; };

WaterPixel WaterPS(WaterVertex v, bool front : SV_IsFrontFace)
{
    // (what takes derivatives first)
    float3 p = v.place, world = p+WaterEye;
    float2 still = v.more.xy+WaterEye.xz;
    WaterLean wind = WaterAt(still);
    float pixel = max(length(ddx(v.more.xy)),length(ddy(v.more.xy)));
    float sun = SunVisibility(world,float3(0,1,0));
    if (WaterRegion.z > 0)
    {
        float2 d = p.xz-WaterRegion.xy;
        clip(WaterRegion.zw-abs(float2(dot(d,WaterAlong),d.y*WaterAlong.x-d.x*WaterAlong.y)));
    }

    float2 uv = v.clip.xy*RayScreen.xy;
    float depth = v.more.w, far = length(p);
    float3 view = -p/max(far,1e-4);
    float bed = BehindDepths.Load(int3((int2)v.clip.xy,0)).a;
    // How deep the ground is under this place, as well as the picture tells it: straight down from the surface to what is seen through it.
    float3 through = RayThrough(uv);
    float under = bed < NoSurfaceDepth ? max(p.y-through.y*bed,0) : 100;
    if (!front) under = 100;
    float calm = lerp(.3,1,saturate(under*.4));

    float2 slope = v.lean.xy/max(v.lean.z,.25)+wind.slope*calm;
    float spread = v.more.z+wind.spread*calm*calm;
    [branch] if (WaterTime.y > .02 && pixel < .03) slope += RainRipples(still,WaterTime.x,WaterTime.y,pixel)*.5;
    float3 n = normalize(float3(-slope.x,1,-slope.y));
    if (!front) n = -n;
    // (a lean that would face away from the eye shows its near side instead)
    float away = dot(n,view);
    if (away < .02) n = normalize(n+view*(.02-away));
    float nv = saturate(dot(n,view));

    // What is seen through the surface, shifted by its lean, unless that would fetch something in front of the water.
    float room = saturate(min(under,(bed-depth)*.5));
    float3 leaning = float3(n.x,0,n.z)*(front ? 1 : -1);
    float2 shift = float2(dot(leaning,ViewRight),-dot(leaning,ViewUp))*(WaterMore.y*room*.25/max(1,depth*.25));
    float2 seenAt = clamp(uv+shift,RayScreen.xy,1-RayScreen.xy);
    float seenDepth = BehindDepths.SampleLevel(seenAt,0).a;
    if (seenDepth < depth+.02) { seenAt = uv; seenDepth = bed; }
    float3 seen = Behind.SampleLevel(seenAt,0).rgb;
    float way = seenDepth < NoSurfaceDepth ? max(seenDepth-depth,0)*length(RayThrough(seenAt)) : 1000;
    float deep = seenDepth < NoSurfaceDepth ? max(p.y-RayThrough(seenAt).y*seenDepth,0) : 1000;

    float3 light = SunColor*(sun*max(SunDirection.y,0)*.7)+SkyColor;
    float3 r = reflect(-view,n), color;
    float roughness = WaterRoughness(spread), edge = 1;
    float3 toSun = SunDirection;
    WaterSky sky;
    if (front)
    {
        // Under the surface: the ground, its light dimmed on the way down and on the way up, and what the water itself gives back.
        float3 kept = exp(-Absorption*(way+deep*.7));
        float milky = 1-exp(-(WaterMore.x+dot(Absorption,.33))*way);
        float against = saturate(dot(view,-toSun));
        float3 inside = Body*light*milky+Glow*SunColor*(sun*against*against*against*saturate(.4+v.lean.w*1.2+wind.height));
        float3 below = seen*kept*(1-saturate(WaterMore.x*way*.5))+inside;
        r = normalize(float3(r.x,abs(r.y)+sqrt(spread)*.7,r.z));
        float3 mirrored = ReflectedLight(sky,Behind,BehindDepths,WorldClip,float4(WaterTime.z > 0 ? .4 : 0,1.55,.2,.12),world,n,r,roughness*.4);
        color = lerp(below,mirrored,WaterFresnel(nv,spread));
        // The sun's glitter and the lamps'.
        Brdf b = BrdfMetallic(0,0,1-max(roughness,.09));
        float3 middle = normalize(view+toSun);
        float fresnel = .02+.98*pow(1-saturate(dot(view,middle)),5), nl = saturate(dot(n,toSun));
        color += SunColor*(min(SpecularTerm(b,n,toSun,view),400)*fresnel*nl*sun);
        LocalGloss gloss = LocalGlossOf(n,float3(0,1,0),view,max(roughness,.12),.02);
        float3 shine = 0;
        LOCAL_LIGHTS_BEGIN(world,0)
            float3 arrives = light.radiance*LocalShadow(light,float3(0,1,0));
            shine += arrives*LocalHighlight(gloss,light);
            color += Body*arrives*(saturate(light.toward.y)*milky);
        LOCAL_LIGHTS_END
        color += LocalShoulder(shine);

        // Foam: a wash that comes and goes along the shore, and on crests where the waves crowd together.
        float shallow = WaterMore.z > 0 ? saturate(1-under/WaterMore.z) : 0, close = saturate(2-pixel*.5);
        [branch] if ((shallow > 0 || WaterTime.w > 0) && close > 0)
        {
            float pattern = FoamPattern(still,WaterTime.x);
            float wash = shallow*(.55+.45*sin(under*6/max(WaterMore.z,.1)+WaterTime.x*.8+pattern*4));
            float crowd = saturate((1-v.lean.z)*2.2)+saturate(wind.height*.8)*.35;
            float shore = shallow > 0 ? smoothstep(1-wash,1.25-wash*.5,pattern+shallow*.2) : 0;
            float crest = smoothstep(.55,1,crowd*WaterTime.w*1.6+pattern*.45)*saturate(WaterTime.w*4);
            float foam = saturate(shore+crest);
            float3 lit = light*.62;
            LOCAL_LIGHTS_BEGIN(world,0)
                lit += light.radiance*(saturate(light.toward.y)*LocalShadow(light,float3(0,1,0))*.6);
            LOCAL_LIGHTS_END
            color = lerp(color,lit,foam*.85*close);
        }
        // Where the water runs out onto the ground it goes out into it.
        edge = WaterMore.w > 0 ? saturate(under/WaterMore.w) : 1;
        color = lerp(seen,color,edge);
    }
    else
    {
        // From below: the world above through a round window, and past its rim the water's own dark mirrored back.
        float sine = 1.33*sqrt(saturate(1-nv*nv));
        float window = 1-smoothstep(.9,1,sine);
        color = lerp(Body*light*1.2,seen,window*.98);
    }

    WaterPixel o;
    o.scene = float4(color,depth/(32+depth));
    o.ambientDepth = float4(0,0,0,depth);
    o.number = 0;
    return o;
}

struct ScreenVertex { float4 clip : SV_Position; float2 uv : TEXCOORD0; };
ScreenVertex Whole(float4 position : POSITION0, float2 uv : TEXCOORD0) { ScreenVertex o; o.clip = position; o.uv = uv; return o; }
//! sampler CopyColour filter=Point address=Clamp
//! sampler CopyDepth filter=Point address=Clamp
[[vk::binding(24, 0)]] Sampler2D CopyColour;
[[vk::binding(25, 0)]] Sampler2D CopyDepth;
float4 CopyPS(ScreenVertex v) : SV_Target0 { return float4(CopyColour.SampleLevel(v.uv,0).rgb,CopyDepth.SampleLevel(v.uv,0).a); }

// The picture of an eye under the surface: dimmed and coloured by the water between, up to the surface or the ground. Split by
// where the glass of the camera itself is under it.
float4 UnderLean;     // the surface over the eye's height, its slope along x and z there, the near plane
float4 UnderPS(ScreenVertex v) : SV_Target0
{
    float3 ray = RayThrough(v.uv), glass = ray*UnderLean.w;
    float over = UnderLean.x+dot(UnderLean.yz,glass.xz)-glass.y;
    float4 at = Behind.SampleLevel(v.uv,0);
    float wet = saturate(over/(UnderLean.w*.02)+.5);
    float way = (at.a < NoSurfaceDepth ? at.a : 1000)*length(ray);
    float3 light = SunColor*(max(SunDirection.y,0)*.7)+SkyColor;
    float sink = max(UnderLean.x,0);
    float3 arrives = light*exp(-Absorption*sink), kept = exp(-(Absorption+WaterMore.x*.5)*way);
    float forward = pow(saturate(dot(normalize(ray),SunDirection)),8);
    float3 inside = (Body*arrives*2.2+Glow*SunColor*exp(-Absorption*sink)*forward)*(1-exp(-(WaterMore.x+dot(Absorption,.33))*way));
    return float4(at.rgb*kept+inside,wet);
}

//! technique Water
//!   pass P0 vertex=WaterVS fragment=WaterPS
//! technique Copy
//!   pass P0 vertex=Whole fragment=CopyPS
//! technique Under
//!   pass P0 vertex=Whole fragment=UnderPS
