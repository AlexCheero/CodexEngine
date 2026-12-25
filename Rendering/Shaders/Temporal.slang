#include "Legacy.inc.slang"
//! sampler Scene filter=Point address=Clamp
//! sampler History filter=LinearMipPoint address=Clamp
//! sampler Surfaces filter=Point address=Clamp
//! sampler ObjectIds filter=Point address=Clamp
// Temporal anti-aliasing (CodexEngine.Rendering.TemporalAntialiasing). Every frame is drawn a fraction of a pixel
// aside; this pass blends it into the frames before it, each pixel fetched from where its surface was a frame ago.
// The scene holds linear HDR radiance, and in alpha whatever the game keeps there, which is blended alike.
[[vk::binding(16, 0)]] Sampler2D Scene;
#define Current Scene
[[vk::binding(17, 0)]] Sampler2D History;
#define Before History
[[vk::binding(18, 0)]] Sampler2D Surfaces;
#define Depth Surfaces
[[vk::binding(19, 0)]] Sampler2D ObjectIds;   // the moving object each pixel shows (ObjectMotion), 0 for none
#include "ObjectMotion.inc.slang"
float4 SourceSize;     // texel size, dimensions
float4x4 Reproject;    // (ndc·depth, depth, 1) of this frame to the last frame's clip space
float4 Settings;       // share of the new frame, tolerance in deviations, 1/alpha of screen-fixed surfaces or 0,
                       // how many times brighter than its history a pixel must be to start replacing it

float FadeSteady;      // 1 while something fades by dots (DitheredFade.inc.slang)

struct ScreenVertex { float4 Position: SV_Position; float2 UV:TEXCOORD0; };
ScreenVertex Project(float4 position:POSITION0, float2 uv:TEXCOORD0) { ScreenVertex v; v.Position=position; v.UV=uv; return v; }

// Frames are blended as the radiance they hold. Weighing bright pixels down first would steady a glint, and dim
// everything that glows as soon as it moves: the bloom that follows this pass needs the light kept whole.
float4 Now(float2 uv) { return tex2Dlod(Current,float4(uv,0,0)); }

// History through a sharp filter (Catmull-Rom, five bilinear fetches): a plain bilinear fetch softens the image a
// little more every frame it is fetched from between texels.
float4 Past(float2 uv) {
    float2 position = uv*SourceSize.zw;
    float2 centre = floor(position-.5)+.5, f = position-centre, f2 = f*f, f3 = f2*f;
    float2 w0 = -.5*f3+f2-.5*f, w1 = 1.5*f3-2.5*f2+1, w2 = -1.5*f3+2*f2+.5*f, w3 = .5*f3-.5*f2;
    float2 w12 = w1+w2;
    float2 t0 = (centre-1)*SourceSize.xy, t12 = (centre+w2/w12)*SourceSize.xy, t3 = (centre+2)*SourceSize.xy;
    float4 sum = tex2Dlod(Before,float4(t12.x,t0.y,0,0))*(w12.x*w0.y)
        + tex2Dlod(Before,float4(t0.x,t12.y,0,0))*(w0.x*w12.y)
        + tex2Dlod(Before,float4(t12.x,t12.y,0,0))*(w12.x*w12.y)
        + tex2Dlod(Before,float4(t3.x,t12.y,0,0))*(w3.x*w12.y)
        + tex2Dlod(Before,float4(t12.x,t3.y,0,0))*(w12.x*w3.y);
    float weight = w12.x*w0.y+w0.x*w12.y+w12.x*w12.y+w3.x*w12.y+w12.x*w3.y;
    return float4(max(sum.rgb/weight,0),sum.a/weight);
}

float4 Blend(ScreenVertex v): SV_Target0 {
    float2 uv = v.UV, t = SourceSize.xy;
    float4 centre = Now(uv);
    // What the colours around the pixel allow its history to be: their mean, give or take their spread.
    float4 sum = centre, squares = centre*centre, c;
    c = Now(uv+float2(-t.x,-t.y)); sum += c; squares += c*c;
    c = Now(uv+float2(0,-t.y)); sum += c; squares += c*c;
    c = Now(uv+float2(t.x,-t.y)); sum += c; squares += c*c;
    c = Now(uv+float2(-t.x,0)); sum += c; squares += c*c;
    c = Now(uv+float2(t.x,0)); sum += c; squares += c*c;
    c = Now(uv+float2(-t.x,t.y)); sum += c; squares += c*c;
    c = Now(uv+float2(0,t.y)); sum += c; squares += c*c;
    c = Now(uv+float2(t.x,t.y)); sum += c; squares += c*c;
    float count = 9;
    [branch] if (FadeSteady > 0) {
        // Seven more make 4x4 pixels, which hold each place of the fade's pattern once: nine can miss all the dots of a faint one, and
        // its history would be held to a picture without them.
        [unroll] for (int i = -1; i <= 2; i++) { c = Now(uv+float2(2,i)*t); sum += c; squares += c*c; }
        [unroll] for (int j = -1; j <= 1; j++) { c = Now(uv+float2(j,2)*t); sum += c; squares += c*c; }
        count = 16;
    }
    float4 mean = sum/count, spread = sqrt(max(squares/count-mean*mean,0))*Settings.y;
    // The nearest surface among the pixel and its four neighbours: an edge then moves with what is in front.
    float own = tex2Dlod(Depth,float4(uv,0,0)).a, depth = own, farthest = 0, beside = 1e30, d;
    float2 nearest = uv;
    d = tex2Dlod(Depth,float4(uv+float2(-t.x,0),0,0)).a; beside = min(beside,d); farthest = max(farthest,d); if (d<depth) { depth = d; nearest = uv+float2(-t.x,0); }
    d = tex2Dlod(Depth,float4(uv+float2(t.x,0),0,0)).a; beside = min(beside,d); farthest = max(farthest,d); if (d<depth) { depth = d; nearest = uv+float2(t.x,0); }
    d = tex2Dlod(Depth,float4(uv+float2(0,-t.y),0,0)).a; beside = min(beside,d); farthest = max(farthest,d); if (d<depth) { depth = d; nearest = uv+float2(0,-t.y); }
    d = tex2Dlod(Depth,float4(uv+float2(0,t.y),0,0)).a; beside = min(beside,d); farthest = max(farthest,d); if (d<depth) { depth = d; nearest = uv+float2(0,t.y); }
    float4 place = float4((uv*float2(2,-2)+float2(-1,1))*depth,depth,1);
    float4 before = mul(place,Reproject);
    // What moves on its own is followed by its own way back rather than the camera's.
    if (ObjectMotionCount>0) {
        float number = tex2Dlod(ObjectIds,float4(nearest,0,0)).r;
        if (Moves(number)) before = MovedFrom(place,number);
    }
    float2 old = before.xy/max(before.w,1e-4)*float2(.5,-.5)+.5;
    // A surface fixed to the screen was at the same pixel.
    old = lerp(old,uv,step(.5,centre.a*Settings.z));
    float weight = Settings.x;
    // One dot of a dithered fade: a pixel nearer than the four beside it, or farther than they are. Such dots, or the bright place behind them,
    // are several times brighter than their average, and must not take its place.
    float lone = max(step(own*1.002,beside),step(farthest*1.002,own))*FadeSteady;
    if (before.w <= 0 || any(old < 0) || any(old > 1)) weight = 1;
    float4 history = clamp(Past(old),mean-spread,mean+spread);
    // Something that moves on its own and has no number (an effect, a swinging arm) is not followed, and where it glows
    // its history holds what was behind it a frame ago: blended in, a moving glint or a glowing rim would lose most of its light. A pixel
    // several times brighter than its history takes the new frame instead. Still surfaces stay well below that,
    // as their history already holds their own average.
    float now = max(centre.r,max(centre.g,centre.b)), then = max(history.r,max(history.g,history.b));
    weight = lerp(weight,1,(1-lone)*saturate((now/max(then,1e-3)-Settings.w)/(2*Settings.w)));
    return lerp(history,centre,weight);
}
//! technique Temporal
//!   pass P0 vertex=Project fragment=Blend
