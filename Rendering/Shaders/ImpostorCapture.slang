#include "Legacy.inc.slang"
// Pictures of a body's rigid pieces for Impostors.inc.slang (CodexEngine.Rendering.Impostors.ImpostorCapture): Picture draws a piece from one side,
// Resolve brings FINE x FINE samples down to a texel, Chain copies the finished atlases to where their smaller levels are made.
#define FINE 3
//! sampler Map address=Wrap
[[vk::binding(16, 0)]] Sampler2D Map;
//! sampler Mask address=Wrap
[[vk::binding(17, 0)]] Sampler2D Mask;
//! sampler Source0 filter=Point address=Clamp
[[vk::binding(18, 0)]] Sampler2D Source0;
//! sampler Source1 filter=Point address=Clamp
[[vk::binding(19, 0)]] Sampler2D Source1;
//! sampler Source2 filter=Point address=Clamp
[[vk::binding(20, 0)]] Sampler2D Source2;
//! sampler Source3 filter=Point address=Clamp
[[vk::binding(21, 0)]] Sampler2D Source3;
float4 Middle;            // the segment's middle and radius
float3 Right, Up, Toward; // the picture's axes: ImpostorViews.Basis
float3 Tint;
float Cutoff, Shrink;
float4 Metalness, Smoothness, Occlusion, Glow;   // rows over (mask.rgb, 1)

struct PictureIn { float3 position : POSITION0; float3 normal : NORMAL0; float2 uv : TEXCOORD0; float4 gainRegion : TEXCOORD1; };
struct PictureLit { float4 clip : SV_Position; float3 normal : TEXCOORD0; float2 uv : TEXCOORD1; float3 gain : TEXCOORD2; float height : TEXCOORD3; nointerpolation float region : TEXCOORD4; };
struct Pictures { float4 albedo : SV_Target0; float4 normalHeight : SV_Target1; float4 surface : SV_Target2; float4 emission : SV_Target3; };
struct Taken { float4 albedo : SV_Target0; float4 normalHeight : SV_Target1; float4 surface : SV_Target2; };

PictureLit PictureVS(PictureIn v)
{
    float3 p = (v.position-v.normal*Shrink-Middle.xyz)/Middle.w;
    PictureLit o;
    o.height = dot(p,Toward)*.5+.5;
    // Texels run along -Right and Up: the clip space's down is a texture's up.
    o.clip = float4(-dot(p,Right),-dot(p,Up),1-o.height,1);
    o.normal = v.normal; o.uv = v.uv; o.gain = v.gainRegion.rgb; o.region = v.gainRegion.w;
    return o;
}
Pictures PicturePS(PictureLit v)
{
    float4 texel = tex2D(Map,v.uv), m = float4(tex2D(Mask,v.uv).rgb,1);
    clip(Cutoff > 0 ? texel.a-Cutoff : 1);
    float3 n = normalize(v.normal);
    // The inside of a sleeve or a sheet's back is lit as the side that is seen.
    if (dot(n,Toward) < -.2) n = -n;
    Pictures o;
    o.albedo = float4(saturate(texel.rgb*Tint*v.gain),(floor(v.region+.5)+1)/255);
    o.normalHeight = float4(n*.5+.5,saturate(v.height));
    o.surface = float4(saturate(float3(dot(m,Metalness),dot(m,Smoothness),dot(m,Occlusion))),1);
    o.emission = float4(o.albedo.rgb*saturate(dot(m,Glow)),1);
    return o;
}

float Side;       // a picture's texels
float2 Views;     // columns and rows
float Cover;      // the share of a texel that puts the edge through it

struct ScreenLit { float4 clip : SV_Position; float2 uv : TEXCOORD0; };
ScreenLit ScreenVS(float2 corner : POSITION0)
{
    ScreenLit o;
    o.clip = float4(corner,0,1); o.uv = float2(corner.x*.5+.5,.5-corner.y*.5);
    return o;
}
// The mean of what covers a texel; its share of the texel is returned.
float Texel(int2 at, out Pictures o)
{
    float4 albedo = 0, normal = 0, surface = 0; float3 emission = 0; float n = 0;
    [unroll] for (int y=0; y<FINE; y++)
        [unroll] for (int x=0; x<FINE; x++)
        {
            int3 p = int3(at*FINE+int2(x,y),0);
            float4 s = Source2.Load(p);
            if (s.a < .5) continue;
            float4 a = Source0.Load(p), h = Source1.Load(p);
            // (regions are numbers: the first one's, not their mean)
            if (n == 0) albedo.a = a.a;
            albedo.rgb += a.rgb; normal += float4(h.xyz*2-1,h.w); surface += s; emission += Source3.Load(p).rgb; n++;
        }
    float over = 1/max(n,1);
    o.albedo = float4(albedo.rgb*over,albedo.a);
    o.normalHeight = float4(normal.xyz/max(length(normal.xyz),1e-4)*.5+.5,normal.w*over);
    o.surface = float4(surface.rgb*over,0);
    o.emission = float4(emission*over,1);
    return n/(FINE*FINE);
}
static const int2 Around[8] = {int2(1,0),int2(-1,0),int2(0,1),int2(0,-1),int2(1,1),int2(-1,1),int2(1,-1),int2(-1,-1)};
Pictures Resolved(float2 uv)
{
    int side = (int)(Side+.5);
    int2 at = (int2)(uv*Views*Side), view = at/side*side;
    Pictures o;
    float share = Texel(at,o);
    // Beside the surface its nearest colours go on, so that filtering and smaller levels mix in nothing foreign.
    float found = share;
    [loop] for (int reach=1; reach<side && found==0; reach=reach<4 ? reach+1 : reach*3/2)
        [loop] for (int i=0; i<8 && found==0; i++)
        {
            int2 near = at+Around[i]*reach;
            if (any(near < view) || any(near >= view+side)) continue;
            found = Texel(near,o);
        }
    if (found == 0) { o.albedo = 0; o.normalHeight = .5; o.surface = 0; o.emission = float4(0,0,0,1); }
    o.surface.a = share < Cover ? .5*share/Cover : .5+.5*(share-Cover)/(1-Cover);
    return o;
}
Pictures ResolveGlowPS(ScreenLit v) { return Resolved(v.uv); }
Taken ResolvePS(ScreenLit v) { Pictures p = Resolved(v.uv); Taken o; o.albedo = p.albedo; o.normalHeight = p.normalHeight; o.surface = p.surface; return o; }

Taken ChainPS(ScreenLit v)
{
    int3 at = int3((int2)v.clip.xy,0);
    Taken o; o.albedo = Source0.Load(at); o.normalHeight = Source1.Load(at); o.surface = Source2.Load(at);
    return o;
}
Pictures ChainGlowPS(ScreenLit v)
{
    int3 at = int3((int2)v.clip.xy,0);
    Pictures o; o.albedo = Source0.Load(at); o.normalHeight = Source1.Load(at); o.surface = Source2.Load(at); o.emission = Source3.Load(at);
    return o;
}
//! technique Picture
//!   pass P0 vertex=PictureVS fragment=PicturePS
//! technique Resolve
//!   pass P0 vertex=ScreenVS fragment=ResolvePS
//! technique ResolveGlow
//!   pass P0 vertex=ScreenVS fragment=ResolveGlowPS
//! technique Chain
//!   pass P0 vertex=ScreenVS fragment=ChainPS
//! technique ChainGlow
//!   pass P0 vertex=ScreenVS fragment=ChainGlowPS
