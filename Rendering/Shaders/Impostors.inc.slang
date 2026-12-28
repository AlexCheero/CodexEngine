#ifndef CODEX_IMPOSTORS
#define CODEX_IMPOSTORS
// Distant bodies as cards, one for each rigid piece (CodexEngine.Rendering.Impostors; Docs/Impostors.md). A card faces the eye; its surface is
// found in the three pictures round the eye's direction, taken beforehand from all over a sphere, by following the eye's ray to the heights they
// hold. So a piece has depth of its own, turns without a jump, and cuts into its neighbours as the mesh does.
//
//     #define IMPOSTOR_POSE(row,joint) BonePose(row,joint)   // see below
//     #include "Impostors.inc.slang"
//     ImpostorCard CardVertex(float2 corner : POSITION0, ImpostorInstance i) { return PlaceImpostor(corner,i,ViewProjection); }
//     Out CardFragment(ImpostorCard card)
//     {
//         // the game's fade, by card.state.y, then
//         ImpostorHit hit = TraceImpostor(card,ViewProjection);      // clips where there is nothing
//         // the game's light, from hit; its SV_Depth is hit.depth
//     }
//
// Before including, a game may define:
//   IMPOSTOR_POSE(row,joint)  a float3x4 out of its pose atlas; row and joint are floats. Without it only cards posed on the CPU are drawn.
//   IMPOSTOR_ORIGIN           what is taken off world places before ViewProjection (a floating origin)
//   IMPOSTOR_REGIONS          parts have regions that instances hide
//   IMPOSTOR_STEPS            steps along the ray, 6; 0: one flat look, cheaper, for pictures of few texels
//   IMPOSTOR_EMISSION 0       no picture gives off light: one sampler less
//   IMPOSTOR_ALBEDO_BINDING, _NORMAL_, _SURFACE_, _EMISSION_   32 to 35 if it uses those itself
#ifndef IMPOSTOR_STEPS
#define IMPOSTOR_STEPS 6
#endif
#ifndef IMPOSTOR_ORIGIN
#define IMPOSTOR_ORIGIN 0
#endif
#ifndef IMPOSTOR_EMISSION
#define IMPOSTOR_EMISSION 1
#endif
#ifndef IMPOSTOR_ALBEDO_BINDING
#define IMPOSTOR_ALBEDO_BINDING 32
#endif
#ifndef IMPOSTOR_NORMAL_BINDING
#define IMPOSTOR_NORMAL_BINDING 33
#endif
#ifndef IMPOSTOR_SURFACE_BINDING
#define IMPOSTOR_SURFACE_BINDING 34
#endif
#ifndef IMPOSTOR_EMISSION_BINDING
#define IMPOSTOR_EMISSION_BINDING 35
#endif
#define IMPOSTOR_COLUMNS 8
//! sampler ImpostorAlbedo filter=LinearMipPoint address=Clamp
[[vk::binding(IMPOSTOR_ALBEDO_BINDING, 0)]] Sampler2D ImpostorAlbedo;
//! sampler ImpostorNormalDepth filter=LinearMipPoint address=Clamp
[[vk::binding(IMPOSTOR_NORMAL_BINDING, 0)]] Sampler2D ImpostorNormalDepth;
//! sampler ImpostorSurface filter=LinearMipPoint address=Clamp
[[vk::binding(IMPOSTOR_SURFACE_BINDING, 0)]] Sampler2D ImpostorSurface;
#if IMPOSTOR_EMISSION
//! sampler ImpostorEmission filter=LinearMipPoint address=Clamp
[[vk::binding(IMPOSTOR_EMISSION_BINDING, 0)]] Sampler2D ImpostorEmission;
#endif
float4 ImpostorAtlas;    // width, height, rows of views, the last level
float4 ImpostorToward;   // w 0: the eye's place, from IMPOSTOR_ORIGIN; w 1: a direction toward an eye without a place (the sun's)

struct ImpostorInstance
{
    float4 x : TEXCOORD1; float4 y : TEXCOORD2; float4 z : TEXCOORD3;
    float4 pose : TEXCOORD4;     // row, other row, the other's share, joint (below 0: posed already)
    float4 sphere : TEXCOORD5;
    float4 tile : TEXCOORD6;     // texels: the first picture's corner, the step to the next, the used part
    float4 state : TEXCOORD7;    // lift, fade, object number
    float4 look : TEXCOORD8;     // the game's
    float2 hide : TEXCOORD9;
};
struct ImpostorCard
{
    float4 clip : SV_Position;
    float3 position : TEXCOORD0;                    // on the card, in the world (less the origin)
    float2 corner : TEXCOORD1;                      // -1 to 1
    nointerpolation float4 x : TEXCOORD2;           // where the segment's axes go; w: its radius
    nointerpolation float4 y : TEXCOORD3;
    nointerpolation float4 z : TEXCOORD4;
    nointerpolation float3 toEye : TEXCOORD5;       // in the segment's space
    nointerpolation float4 tile : TEXCOORD6;
    nointerpolation float4 state : TEXCOORD7;
    nointerpolation float4 look : TEXCOORD8;
    nointerpolation float2 hide : TEXCOORD9;
};
struct ImpostorHit
{
    float3 albedo;            // as displayed
    float3 normal;            // in the world
    float metalness, smoothness, occlusion;
    float3 emission;
    float3 position;          // in the world (less the origin)
    float3 onBody;            // from the segment's middle in its own space, metres: for patterns that stay on the body
    float viewDepth, depth;   // clip w; what SV_Depth takes
};

// ImpostorViews.cs says the same.
float2 ImpostorSign(float2 v) { return float2(v.x>=0 ? 1 : -1,v.y>=0 ? 1 : -1); }
float2 ImpostorEncode(float3 n)
{
    n /= dot(abs(n),1);
    float2 p = n.xz;
    if (n.y < 0) p = (1-abs(p.yx))*ImpostorSign(p);
    return p*.5+.5;
}
float3 ImpostorDecode(float2 at)
{
    float2 p = at*2-1;
    float3 n = float3(p.x,1-abs(p.x)-abs(p.y),p.y);
    if (n.y < 0) n.xz = (1-abs(n.zx))*ImpostorSign(n.xz);
    return normalize(n);
}
void ImpostorBasis(float3 d, out float3 right, out float3 up)
{
    right = normalize(cross(abs(d.y)>.99 ? float3(0,0,1) : float3(0,1,0),d));
    up = cross(d,right);
}
// A view past the square's edge is one on it: the sphere closes there.
float2 ImpostorWrap(float2 c, float rows)
{
    if (c.x < 0) { c.x = -c.x-1; c.y = rows-1-c.y; }
    if (c.x >= IMPOSTOR_COLUMNS) { c.x = 2*IMPOSTOR_COLUMNS-1-c.x; c.y = rows-1-c.y; }
    if (c.y < 0) { c.y = -c.y-1; c.x = IMPOSTOR_COLUMNS-1-c.x; }
    if (c.y >= rows) { c.y = 2*rows-1-c.y; c.x = IMPOSTOR_COLUMNS-1-c.x; }
    return c;
}

ImpostorCard PlaceImpostor(float2 corner, ImpostorInstance i, float4x4 viewProjection)
{
    // (the two large numbers meet first, and exactly)
    precise float3 shift = float3(i.x.w,i.y.w,i.z.w)-IMPOSTOR_ORIGIN;
    float3x4 m = float3x4(float4(i.x.xyz,shift.x),float4(i.y.xyz,shift.y),float4(i.z.xyz,shift.z));
#ifdef IMPOSTOR_POSE
    if (i.pose.w >= 0)
    {
        float3x4 p = IMPOSTOR_POSE(i.pose.x,i.pose.w);
        if (i.pose.z > 0) p = p+(IMPOSTOR_POSE(i.pose.y,i.pose.w)-p)*i.pose.z;
        m = mul(m,float4x4(p[0],p[1],p[2],float4(0,0,0,1)));
    }
#endif
    float3 x = float3(m[0].x,m[1].x,m[2].x), y = float3(m[0].y,m[1].y,m[2].y), z = float3(m[0].z,m[1].z,m[2].z);
    float3 middle = mul(m,float4(i.sphere.xyz,1));
    float3 toEye = ImpostorToward.w>.5 ? ImpostorToward.xyz : ImpostorToward.xyz-middle;
    // The eye's direction in the segment's space, whatever the matrix does to lengths and angles.
    float3 a = cross(y,z), b = cross(z,x), c = cross(x,y);
    float3 local = float3(dot(toEye,a),dot(toEye,b),dot(toEye,c))*(dot(x,a)<0 ? -1 : 1);
    ImpostorCard o;
    if (dot(local,local) < 1e-30)   // a joint collapsed to hide what it carries
    {
        o = (ImpostorCard)0; o.clip = float4(0,0,-1,1);
        return o;
    }
    local = normalize(local);
    middle += normalize(toEye)*i.state.x;
    float3 right, up;
    ImpostorBasis(local,right,up);
    float3 at = (right*corner.x+up*corner.y)*i.sphere.w;
    o.position = middle+x*at.x+y*at.y+z*at.z;
    o.clip = mul(float4(o.position,1),viewProjection);
    o.corner = corner;
    o.x = float4(x,i.sphere.w); o.y = float4(y,0); o.z = float4(z,0);
    o.toEye = local; o.tile = i.tile; o.state = i.state; o.look = i.look; o.hide = i.hide;
    return o;
}

bool ImpostorHidden(float code, float2 hide)
{
    int region = (int)(code*255+.5)-1;
    return region>=0 && region<48 && ((uint)(region<24 ? hide.x : hide.y)>>(uint)(region%24)&1u)!=0;
}

struct ImpostorProbe { float3 albedo, normal, surface, emission; float along, coverage; };
// One picture, where the eye's ray meets the surface it shows. Lengths are in diameters. `plane`: the place on the card.
ImpostorProbe ProbeImpostor(float2 cell, float3 plane, ImpostorCard card, float2 edge, float level)
{
    float rows = ImpostorAtlas.z;
    cell = ImpostorWrap(cell,rows);
    float3 view = ImpostorDecode((cell+.5)/float2(IMPOSTOR_COLUMNS,rows)), right, up;
    ImpostorBasis(view,right,up);
    float2 at = float2(-dot(plane,right),dot(plane,up))+.5, along = float2(-dot(card.toEye,right),dot(card.toEye,up));
    float2 corner = (card.tile.xy+cell*card.tile.z)/ImpostorAtlas.xy, size = card.tile.w/ImpostorAtlas.xy;
    float height = dot(plane,view);
    ImpostorProbe p;
#if IMPOSTOR_STEPS > 0
    // The secant method, kept inside the sphere by halving.
    float over = rcp(max(dot(card.toEye,view),.1)), chord = sqrt(max(0,.25-dot(plane,plane)));
    float low = -chord, high = chord, now = 0, last = 0, lastMiss = 0, miss = 1e4, found = 0;
    [loop] for (int k=0; k<IMPOSTOR_STEPS; k++)
    {
        float seen = tex2Dlod(ImpostorNormalDepth,float4(corner+clamp(at+along*now,edge,1-edge)*size,0,level)).a-.5;
        float off = now-(seen-height)*over;
        if (abs(off) < miss) { miss = abs(off); found = now; }
        if (off < 0) low = now; else high = now;
        float next = now-off;
        if (k > 0)
        {
            float slope = off-lastMiss;
            next = abs(slope)>1e-5 ? now-off*(now-last)/slope : (low+high)*.5;
        }
        if (next<low || next>high) next = (low+high)*.5;
        last = now; lastMiss = off; now = next;
    }
    float2 uv = at+along*found;
    p.along = found;
#else
    // Where the ray crosses the picture's middle plane.
    float over = rcp(max(dot(card.toEye,view),.3)), cross0 = -height*over;
    float2 uv = at+along*cross0;
#endif
    float2 held = clamp(uv,edge,1-edge);
    float4 texel = float4(corner+held*size,0,level);
    float4 normal = tex2Dlod(ImpostorNormalDepth,texel), surface = tex2Dlod(ImpostorSurface,texel);
    p.albedo = tex2Dlod(ImpostorAlbedo,texel).rgb;
    p.normal = normal.xyz*2-1; p.surface = surface.rgb;
#if IMPOSTOR_EMISSION
    p.emission = tex2Dlod(ImpostorEmission,texel).rgb;
#else
    p.emission = 0;
#endif
    float soft = max(max(abs(ddx(surface.a)),abs(ddy(surface.a))),1.0/255);
    p.coverage = saturate((surface.a-.5)/soft+.5)*(all(uv>=0) && all(uv<=1) ? 1 : 0);
#if IMPOSTOR_STEPS > 0
    float tolerance = .012+max(length(ddx(at)),length(ddy(at)));
    p.coverage *= 1-smoothstep(tolerance,3*tolerance,miss);
#else
    p.along = cross0+(normal.a-.5)*over;
#endif
#ifdef IMPOSTOR_REGIONS
    int2 whole = (int2)(card.tile.xy+cell*card.tile.z+min(held*card.tile.w,card.tile.w-1));
    if (ImpostorHidden(ImpostorAlbedo.Load(int3(whole,0)).a,card.hide)) p.coverage = 0;
#endif
    return p;
}
float ImpostorAgree(float a, float b, float ta, float tb) { float t = max(ta,tb); return 1-smoothstep(t,2*t,abs(a-b)); }

// Takes derivatives and clips: call it before any branch.
ImpostorHit TraceImpostor(ImpostorCard card, float4x4 viewProjection)
{
    float3 d = card.toEye, right, up;
    ImpostorBasis(d,right,up);
    float2 across = card.corner*.5;
    float3 plane = right*across.x+up*across.y;
    float2 grid = ImpostorEncode(d)*float2(IMPOSTOR_COLUMNS,ImpostorAtlas.z)-.5, cell = floor(grid), f = grid-cell;
    bool far = f.x+f.y > 1;
    float3 share = far ? float3(f.x+f.y-1,1-f.x,1-f.y) : float3(1-f.x-f.y,f.x,f.y);
    float span = max(length(ddx(across)),length(ddy(across)))*card.tile.w;   // texels a pixel
    float level = clamp(floor(log2(max(1,span))+.5),0,ImpostorAtlas.w);
    float2 edge = exp2(level)*.5/card.tile.w;
    ImpostorProbe a = ProbeImpostor(cell+(far ? float2(1,1) : float2(0,0)),plane,card,edge,level);
    ImpostorProbe b = ProbeImpostor(cell+(far ? float2(0,1) : float2(1,0)),plane,card,edge,level);
    ImpostorProbe c = ProbeImpostor(cell+(far ? float2(1,0) : float2(0,1)),plane,card,edge,level);
    float3 there = float3(a.coverage,b.coverage,c.coverage), depths = float3(a.along,b.along,c.along), weights = share*there;
#if IMPOSTOR_STEPS > 0
    // Pictures that found the same surface hold together; one that found another behind or before it gives way.
    float3 tolerance = .015+min(2*max(abs(ddx(depths)),abs(ddy(depths))),.025);
    float ab = ImpostorAgree(depths.x,depths.y,tolerance.x,tolerance.y);
    float ac = ImpostorAgree(depths.x,depths.z,tolerance.x,tolerance.z);
    float bc = ImpostorAgree(depths.y,depths.z,tolerance.y,tolerance.z);
    float3 support = float3(dot(weights,float3(1,ab,ac)),dot(weights,float3(ab,1,bc)),dot(weights,float3(ac,bc,1)));
    float3 held = support*there;
    float3 trust = saturate(support/max(max(max(held.x,held.y),held.z),1e-5));
    weights *= trust*trust;
    float3 outline = there*smoothstep(0,.15,share);
    clip(max(max(outline.x,outline.y),outline.z)-frac(52.9829189*frac(dot(floor(card.clip.xy),float2(.06711056,.00583715))))-1e-5);
#else
    clip(dot(weights,1)-.5);
#endif
    weights /= max(dot(weights,1),1e-5);
    ImpostorHit o;
    o.albedo = a.albedo*weights.x+b.albedo*weights.y+c.albedo*weights.z;
    float3 surface = a.surface*weights.x+b.surface*weights.y+c.surface*weights.z;
    o.metalness = surface.x; o.smoothness = surface.y; o.occlusion = surface.z;
    o.emission = a.emission*weights.x+b.emission*weights.y+c.emission*weights.z;
    float3 n = a.normal*weights.x+b.normal*weights.y+c.normal*weights.z;
    float3 x = card.x.xyz, y = card.y.xyz, z = card.z.xyz;
    o.normal = normalize((cross(y,z)*n.x+cross(z,x)*n.y+cross(x,y)*n.z)*(dot(x,cross(y,z))<0 ? -1 : 1));
    float along = dot(depths,weights), diameter = 2*card.x.w;
    o.onBody = (plane+d*along)*diameter;
    o.position = card.position+(x*d.x+y*d.y+z*d.z)*(along*diameter);
    float4 clipped = mul(float4(o.position,1),viewProjection);
    o.viewDepth = clipped.w; o.depth = clipped.z/clipped.w;
    return o;
}
#endif
