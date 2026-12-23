#include "Legacy.inc.slang"
// The clear sky's light, worked out from the air itself (CodexEngine.Rendering.ScatteredSky): sunlight scattered once by the
// air and the haze along each look, what is scattered more often as an even share, and the ozone that keeps twilight blue.
// Drawn into a small map over the upper half of the sky: across, the sine of half the angle round from the sun; down, the
// square root of how high the look points, so the horizon and the sun's side get most of the texels.
float4 Sun;        // toward the sun, w how hazy the air is (1: clean)
float4 Amount;     // the sun's light, how much the brightest parts are held back, the haze's forward throw

struct ScreenVertex { float4 Position: SV_Position; float2 UV:TEXCOORD0; };
ScreenVertex Project(float4 position:POSITION0, float2 uv:TEXCOORD0) { ScreenVertex v; v.Position=position; v.UV=uv; return v; }

static const float Ground = 6360e3, Top = 6460e3;
static const float3 AirScatter = float3(5.802,13.558,33.1)*1e-6, Ozone = float3(.650,1.881,.085)*1e-6;
static const float HazeScatter = 3.996e-6, HazeLoss = 8.396e-6;

// The air's, the haze's and the ozone's density at a height (m).
float3 Density(float h) { return float3(exp(-h/8000),exp(-h/1200),saturate(1-abs(h-25000)/15000)); }
float3 Loss(float3 d) { return AirScatter*d.x+HazeLoss*Sun.w*d.y+Ozone*d.z; }
float OutTo(float3 o, float3 d, float r) { float b=dot(o,d), q=b*b-dot(o,o)+r*r; return -b+sqrt(max(q,0)); }
float3 SunlightAt(float3 p) {
    float b = dot(p,Sun.xyz), q = b*b-dot(p,p)+Ground*Ground;
    if (q>0 && b<0) return 0;                  // behind the earth
    float t = OutTo(p,Sun.xyz,Top), before = 0;
    float3 sum = 0;
    [loop] for (int i=1; i<=10; i++) {
        float next = t*(i*.1)*(i*.1);
        sum += Loss(Density(length(p+Sun.xyz*((before+next)*.5))-Ground))*(next-before);
        before = next;
    }
    return exp(-sum);
}
float4 Scatter(ScreenVertex v): SV_Target0 {
    float side = v.UV.x, up = v.UV.y*v.UV.y;
    // (round from the sun's own direction over the ground)
    float turn = 1-2*side*side, aside = 2*side*sqrt(saturate(1-side*side)), flat = sqrt(saturate(1-up*up));
    float2 ahead = dot(Sun.xz,Sun.xz)>1e-6 ? normalize(Sun.xz) : float2(1,0);
    float3 d = float3((ahead.x*turn-ahead.y*aside)*flat,up,(ahead.y*turn+ahead.x*aside)*flat);
    float3 eye = float3(0,Ground+100,0);
    float mu = dot(d,Sun.xyz), g = Amount.z;
    float air = .0596831*(1+mu*mu), haze = .1193662*(1-g*g)*(1+mu*mu)/((2+g*g)*pow(max(1+g*g-2*g*mu,1e-4),1.5));
    float t = OutTo(eye,d,Top), before = 0;
    float3 through = 1, light = 0;
    [loop] for (int i=1; i<=24; i++) {
        float next = t*(i/24.0)*(i/24.0), step = next-before;
        float3 p = eye+d*(before+step*.5), density = Density(length(p)-Ground), loss = Loss(density);
        float3 airy = AirScatter*density.x, hazy = HazeScatter*Sun.w*density.y;
        // What is scattered more than once goes on for a while after the sun has set there.
        float lift = saturate((dot(normalize(p),Sun.xyz)+.18)/.4);
        float3 source = SunlightAt(p)*(airy*air+hazy*haze)+(airy+hazy)*float3(.045,.055,.065)*(lift*lift);
        float3 kept = exp(-loss*step);
        light += through*source*(1-kept)/max(loss,1e-12);
        through *= kept; before = next;
    }
    light *= Amount.x;
    return float4(light/(1+dot(light,float3(.2126,.7152,.0722))*Amount.y),1);
}
//! technique Scatter
//!   pass P0 vertex=Project fragment=Scatter
