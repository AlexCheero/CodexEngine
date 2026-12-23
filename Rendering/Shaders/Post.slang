#include "Legacy.inc.slang"
//! sampler Scene filter=LinearMipPoint address=Clamp
//! sampler LowTexture filter=LinearMipPoint address=Clamp
//! sampler GlowTexture filter=LinearMipPoint address=Clamp
//! sampler ShaftTexture filter=LinearMipPoint address=Clamp
//! sampler DepthTexture filter=Point address=Clamp
//! sampler FocusTexture filter=LinearMipPoint address=Clamp
//! sampler LuminanceTexture filter=Point address=Clamp
//! sampler ExposureTexture filter=Point address=Clamp
//! sampler ObjectIds filter=Point address=Clamp
//! sampler FlareTexture filter=LinearMipPoint address=Clamp
// Camera post-processing: bloom, chromatic aberration, vignette, HDR colour grading and tonemapping.
// The scene texture holds sRGB-encoded HDR radiance; passes decode it and the final pass re-encodes.
#include "Lighting.inc.slang"
#include "Branching.inc.slang"
[[vk::binding(16, 0)]] Sampler2D Scene;
#define Source Scene
[[vk::binding(17, 0)]] Sampler2D LowTexture;
#define LowSampler LowTexture
[[vk::binding(18, 0)]] Sampler2D GlowTexture;
#define GlowSampler GlowTexture
float4 SourceSize, LowSize;                // xy texel size, zw dimensions
float4 BloomParams;                        // threshold, knee, clamp, scatter
float4 BloomComposite;                     // tint rgb * intensity, high quality filtering
float4 GradeParams;                        // post exposure (linear), contrast, saturation, tonemap mode
float3 GradeLift, GradeGamma, GradeGain, GradeShadows, GradeMidtones, GradeHighlights, GradeFilter, GradeBalance;
float4 GradeLimits;
float4 VignetteParams;                     // center xy, intensity, smoothness
float4 VignetteColor;                      // rgb, roundness
float ChromaAmount;
float SceneIsLinear;                       // 1: the scene texture holds linear radiance instead of sRGB-encoded
float2 Output;                             // x: dither amplitude in display units, y: 1 keeps luma in alpha for Smooth
[[vk::binding(19, 0)]] Sampler2D ShaftTexture;
#define ShaftSampler ShaftTexture
float4 ShaftSource;                        // the sun on screen (uv), share of the way to it one blur pass covers, width/height
float4 ShaftLight;                         // tint times strength, then 1 when shafts are drawn
float ShaftThreshold;                      // sky radiance below this feeds no shaft
// Some things are drawn after post-processing, a held weapon for one: they show as lit, with no bloom, vignette,
// exposure or grade. Such a surface marks itself with one negative alpha (PostProcessing.OutsideAlpha) and
// OutsideScale is -1 over that alpha, or 0 for a scene with none. Where a multisampled scene resolves the surface's
// edge against the world, the share of that alpha left on the pixel blends the two treatments.
float OutsideScale;
// Depth of field, motion blur and adaptive exposure (PostStack). The first two read the scene's eye depth along
// the view axis from the alpha of the surface target.
[[vk::binding(20, 0)]] Sampler2D DepthTexture;
#define DepthSampler DepthTexture
[[vk::binding(21, 0)]] Sampler2D FocusTexture;
#define FocusSampler FocusTexture
[[vk::binding(22, 0)]] Sampler2D LuminanceTexture;
#define LuminanceSampler LuminanceTexture
[[vk::binding(23, 0)]] Sampler2D ExposureTexture;
#define ExposureSampler ExposureTexture
[[vk::binding(24, 0)]] Sampler2D ObjectIds;   // the moving object each pixel shows (ObjectMotion), 0 for none
#include "ObjectMotion.inc.slang"
[[vk::binding(25, 0)]] Sampler2D FlareTexture;
float4 FlareParams;                        // strength (0: none), the exposed radiance below which nothing flares, ghosts' spacing, halo's radius
float4x4 Reproject;                        // (ndc·depth, depth, 1) of this frame to the last frame's clip space
float4 MotionParams;                       // shutter share of the frame, longest streak (share of the height), width/height
float4 FocusParams;                        // near blur whole up to x and gone at y, far blur from z and whole at w
float2 FocusRadius;                        // blur radius of what is wholly out of focus, in uv
float4 ExposureParams;                     // log2 of the key less the fixed exposure, lowest and highest EV
float2 ExposureRates;                      // share of the way to the target in one frame: opening up, closing down
float ExposureOn;

// Explicit LOD everywhere: implicit-gradient samples inside dynamic branches read zero after translation.
float3 Fetch(sampler2D s, float2 uv) { return tex2Dlod(s,float4(uv,0,0)).rgb; }
struct ScreenVertex { float4 Position: SV_Position; float2 UV:TEXCOORD0; };
ScreenVertex Project(float4 position:POSITION0, float2 uv:TEXCOORD0) { ScreenVertex v; v.Position=position; v.UV=uv; return v; }
float3 SceneLinear(float2 uv) { float3 c = Fetch(Source,uv); return lerp(SrgbToLinear(c),c,SceneIsLinear); }
// The scene without what stands outside the stack, which casts no bloom.
float3 Graded(float2 uv) {
    float4 c = tex2Dlod(Source,float4(uv,0,0));
    return lerp(SrgbToLinear(c.rgb),c.rgb,SceneIsLinear)*(1-saturate(c.a*OutsideScale));
}

float4 BloomPrefilter(ScreenVertex v): SV_Target0 {
    float t = SourceSize.x; float2 uv = v.UV;
    float3 A=Graded(uv+t*float2(-1,-1)), B=Graded(uv+t*float2(0,-1)), C=Graded(uv+t*float2(1,-1));
    float3 D=Graded(uv+t*float2(-.5,-.5)), E=Graded(uv+t*float2(.5,-.5));
    float3 F=Graded(uv+t*float2(-1,0)), G=Graded(uv), H=Graded(uv+t*float2(1,0));
    float3 I=Graded(uv+t*float2(-.5,.5)), J=Graded(uv+t*float2(.5,.5));
    float3 K=Graded(uv+t*float2(-1,1)), L=Graded(uv+t*float2(0,1)), M=Graded(uv+t*float2(1,1));
    float3 c = BloomComposite.w>0 ? (D+E+I+J)*.125+((A+B+G+F)+(B+C+H+G)+(F+G+L+K)+(G+H+M+L))*.03125 : G;
    c = min(BloomParams.z,c);
    float brightness = max(c.r,max(c.g,c.b));
    float soft = clamp(brightness-BloomParams.x+BloomParams.y,0,2*BloomParams.y);
    soft = soft*soft/(4*BloomParams.y+1e-4);
    c *= max(brightness-BloomParams.x,soft)/max(brightness,1e-4);
    return float4(max(c,0),1);
}
float4 BloomBlurH(ScreenVertex v): SV_Target0 {
    float t = SourceSize.x*2;
    float3 c = Fetch(Source,v.UV+float2(t*-4,0))*.01621622+Fetch(Source,v.UV+float2(t*-3,0))*.05405405
        +Fetch(Source,v.UV+float2(t*-2,0))*.12162162+Fetch(Source,v.UV+float2(t*-1,0))*.19459459
        +Fetch(Source,v.UV)*.22702703
        +Fetch(Source,v.UV+float2(t,0))*.19459459+Fetch(Source,v.UV+float2(t*2,0))*.12162162
        +Fetch(Source,v.UV+float2(t*3,0))*.05405405+Fetch(Source,v.UV+float2(t*4,0))*.01621622;
    return float4(c,1);
}
float4 BloomBlurV(ScreenVertex v): SV_Target0 {
    float t = SourceSize.y;
    float3 c = Fetch(Source,v.UV-float2(0,t*3.23076923))*.07027027+Fetch(Source,v.UV-float2(0,t*1.38461538))*.31621622
        +Fetch(Source,v.UV)*.22702703
        +Fetch(Source,v.UV+float2(0,t*1.38461538))*.31621622+Fetch(Source,v.UV+float2(0,t*3.23076923))*.07027027;
    return float4(c,1);
}
float3 Bicubic(sampler2D s, float2 uv, float4 size) {
    float2 st = uv*size.zw-.5; float2 i = floor(st); float2 f = st-i;
    float2 f2 = f*f, f3 = f2*f;
    float2 w0=(1-3*f+3*f2-f3)/6, w1=(4-6*f2+3*f3)/6, w2=(1+3*f+3*f2-3*f3)/6, w3=f3/6;
    float2 g0 = w0+w1, g1 = w2+w3;
    float2 h0 = (i-.5+w1/g0)*size.xy, h1 = (i+1.5+w3/g1)*size.xy;
    return g0.y*(g0.x*Fetch(s,float2(h0.x,h0.y))+g1.x*Fetch(s,float2(h1.x,h0.y)))
          +g1.y*(g0.x*Fetch(s,float2(h0.x,h1.y))+g1.x*Fetch(s,float2(h1.x,h1.y)));
}
float4 BloomUpsample(ScreenVertex v): SV_Target0 {
    float3 high = Fetch(Source,v.UV);
    float3 low = BloomComposite.w>0 ? Bicubic(LowSampler,v.UV,LowSize) : Fetch(LowSampler,v.UV);
    return float4(lerp(high,low,BloomParams.w),1);
}

float Luma(float3 c) { return dot(c,float3(.2126729,.7151522,.0721750)); }
// Passes that hand the scene on to the rest of the chain write it back the way it came.
float3 SceneEncoded(float3 c) { return lerp(LinearToSrgb(c),c,SceneIsLinear); }
float Outside(float alpha) { return saturate(alpha*OutsideScale); }

// Motion blur: every pixel streaked along the path the camera's movement, or its object's own, took it by while the
// shutter was open. What the camera follows stays sharp in front of a streaked background.
// A surface outside the stack is fixed to the screen: it is not blurred and is not gathered into the blur.
float4 MotionSmear(ScreenVertex v): SV_Target0 {
    float2 uv = v.UV;
    float4 centre = tex2Dlod(Source,float4(uv,0,0));
    float depth = tex2Dlod(DepthSampler,float4(uv,0,0)).a;
    float4 place = float4((uv*float2(2,-2)+float2(-1,1))*depth,depth,1);
    float4 before = mul(place,Reproject);
    bool objects = ObjectMotionCount>0;
    float number = 0;
    if (objects) {
        number = tex2Dlod(ObjectIds,float4(uv,0,0)).r;
        if (Moves(number)) before = MovedFrom(place,number);
    }
    float2 path = (uv-(before.xy/max(before.w,1e-4)*float2(.5,-.5)+.5))*MotionParams.x;
    float reach = length(path*float2(MotionParams.z,1));
    // Less than half a pixel shows nothing.
    if (reach*SourceSize.w<.5) return centre;
    path *= min(1,MotionParams.y/max(reach,1e-6));
    float3 sum = 0; float total = 0;
    [unroll] for (int i=0; i<8; i++) {
        float2 at = uv+path*((i+.5)/8-.5);
        float4 c = tex2Dlod(Source,float4(at,0,0));
        float weight = 1-Outside(c.a);
        // Another object in front of this surface moves its own way: it leaves no ghost in this one's streak.
        if (objects && abs(tex2Dlod(ObjectIds,float4(at,0,0)).r-number)>.5 && tex2Dlod(DepthSampler,float4(at,0,0)).a<depth) weight = 0;
        sum += lerp(SrgbToLinear(c.rgb),c.rgb,SceneIsLinear)*weight; total += weight;
    }
    float3 lit = lerp(SrgbToLinear(centre.rgb),centre.rgb,SceneIsLinear);
    float keep = max(Outside(centre.a),step(before.w,0));
    return float4(SceneEncoded(lerp(sum/max(total,1e-4),lit,max(keep,step(total,0)))),centre.a);
}

// Depth of field. How far out of focus a depth is: 1 for the whole blur, 0 in focus.
float Unfocus(float depth) {
    float near = 1-saturate((depth-FocusParams.x)/max(FocusParams.y-FocusParams.x,1e-4));
    float far = saturate((depth-FocusParams.z)/max(FocusParams.w-FocusParams.z,1e-4));
    return max(near*step(1e-4,FocusParams.y),far);
}
// At half size: the scene, with how far out of focus it is in alpha.
float4 FocusField(ScreenVertex v): SV_Target0 {
    float4 c = tex2Dlod(Source,float4(v.UV,0,0));
    float blur = Unfocus(tex2Dlod(DepthSampler,float4(v.UV,0,0)).a)*(1-Outside(tex2Dlod(Source,float4(v.UV,0,0)).a));
    return float4(lerp(SrgbToLinear(c.rgb),c.rgb,SceneIsLinear),blur);
}
// Sixteen samples over a disc as wide as the pixel is out of focus. Each counts by how far out of focus it is
// itself, so what is sharp does not smear into the blur behind it.
float4 FocusDisc(ScreenVertex v): SV_Target0 {
    float4 centre = tex2Dlod(Source,float4(v.UV,0,0));
    float3 sum = centre.rgb*.0625; float total = .0625;
    [unroll] for (int i=0; i<16; i++) {
        float angle = i*2.39996323, distance = sqrt((i+.5)/16);
        float4 c = tex2Dlod(Source,float4(v.UV+float2(cos(angle),sin(angle))*distance*centre.a*FocusRadius,0,0));
        sum += c.rgb*c.a; total += c.a;
    }
    return float4(sum/total,centre.a);
}
float4 FocusBlend(ScreenVertex v): SV_Target0 {
    float4 c = tex2Dlod(Source,float4(v.UV,0,0));
    float4 soft = tex2Dlod(FocusSampler,float4(v.UV,0,0));
    float blur = max(Unfocus(tex2Dlod(DepthSampler,float4(v.UV,0,0)).a),soft.a)*(1-Outside(c.a));
    float3 lit = lerp(SrgbToLinear(c.rgb),c.rgb,SceneIsLinear);
    return float4(SceneEncoded(lerp(lit,soft.rgb,smoothstep(0,1,saturate(blur*2)))),c.a);
}

// Adaptive exposure. At a quarter of the size: log luminance, each of the four samples averaging four texels.
// Average then takes a quarter of that again, pass after pass, down to one texel: the log of the frame's geometric mean.
float4 LogLuminance(ScreenVertex v): SV_Target0 {
    float sum = 0;
    [unroll] for (int j=0; j<2; j++)
        [unroll] for (int i=0; i<2; i++)
            sum += Luma(SceneLinear(v.UV+SourceSize.xy*(float2(i,j)*2-1)));
    return log2(max(sum*.25,1e-4));
}
float4 AverageDown(ScreenVertex v): SV_Target0 {
    float sum = 0;
    [unroll] for (int j=0; j<2; j++)
        [unroll] for (int i=0; i<2; i++)
            sum += tex2Dlod(Source,float4(v.UV+SourceSize.xy*(float2(i,j)*2-1),0,0)).r;
    return sum*.25;
}
// One texel: last frame's exposure moved toward what brings that mean to the key.
float4 AdaptExposure(ScreenVertex v): SV_Target0 {
    float mean = tex2Dlod(LuminanceSampler,float4(.5,.5,0,0)).r;
    float target = clamp(ExposureParams.x-mean,ExposureParams.y,ExposureParams.z);
    float last = tex2Dlod(Source,float4(.5,.5,0,0)).r;
    return lerp(last,target,target > last ? ExposureRates.x : ExposureRates.y);
}

// Light shafts, first pass: keep the sky around the sun, at a quarter of the size. The scene's alpha is 1 where
// nothing was drawn over the sky, and each of the four samples averages four texels.
float4 ShaftSky(ScreenVertex v): SV_Target0 {
    float3 sum = 0;
    [unroll] for (int j=0; j<2; j++)
        [unroll] for (int i=0; i<2; i++) {
            float4 c = tex2Dlod(Source,float4(v.UV+SourceSize.xy*(float2(i,j)*2-1),0,0));
            float3 radiance = min(lerp(SrgbToLinear(c.rgb),c.rgb,SceneIsLinear),4);
            // Only what outshines the threshold streaks, so a dim sky adds no haze of its own.
            float bright = max(radiance.r,max(radiance.g,radiance.b));
            sum += radiance*(saturate((bright-ShaftThreshold)/max(bright,1e-4))*smoothstep(.985,.999,c.a));
        }
    float2 away = (v.UV-ShaftSource.xy)*float2(ShaftSource.w,1);
    return float4(sum*.25*saturate(1-length(away)/.9),1);
}
// Run twice: smear that light away from the sun. The second run takes steps an eighth as long, which fills
// the gaps between the first one's samples.
float4 ShaftSmear(ScreenVertex v): SV_Target0 {
    float2 stride = (ShaftSource.xy-v.UV)*ShaftSource.z/8;
    float3 sum = 0; float weight = 1, total = 0;
    [unroll] for (int i=0; i<8; i++) { sum += Fetch(Source,v.UV+stride*i)*weight; total += weight; weight *= .86; }
    return float4(sum/total,1);
}

static const float3x3 LinToLMS = {3.90405e-1,5.49941e-1,8.92632e-3, 7.08416e-2,9.63172e-1,1.35775e-3, 2.31082e-2,1.28021e-1,9.36245e-1};
static const float3x3 LMSToLin = {2.85847e+0,-1.62879e+0,-2.48910e-2, -2.10182e-1,1.15820e+0,3.24281e-4, -4.18120e-2,-1.18169e-1,1.06867e+0};
float3 ToLogC(float3 x) { return x>.011361 ? .244161*log10(5.555556*x+.047996)+.386036 : 5.301883*x+.092819; }
float3 FromLogC(float3 x) { return x>5.301883*.011361+.092819 ? (pow(10,(x-.386036)/.244161)-.047996)/5.555556 : (x-.092819)/5.301883; }
// AgX (Troy Sobotka's; Benjamin Wrensch's fit of its curve): colours are mixed a little before the curve, so bright ones pale
// toward white instead of clipping to a pure red, green or blue. The curve is flatter than ACES's, so a little contrast and
// saturation are put back after it.
float3 AgX(float3 x) {
    x = float3(dot(x,float3(.842479,.0784336,.0792237)),dot(x,float3(.0423282,.8784686,.0791661)),dot(x,float3(.0423757,.0784336,.8791430)));
    x = saturate((log2(max(x,1e-10))+12.47393)/16.5);
    float3 x2 = x*x, x4 = x2*x2;
    x = 15.5*x4*x2-40.14*x4*x+31.96*x4-6.868*x2*x+.4298*x2+.1191*x-.00232;
    x = pow(max(x,0),1.4);
    float l = Luma(x); x = l+1.4*(x-l);
    x = float3(dot(x,float3(1.1968790,-.0980209,-.0990297)),dot(x,float3(-.0528969,1.1519031,-.0989612)),dot(x,float3(-.0529716,-.0980435,1.1510737)));
    return pow(saturate(x),2.2);
}
float3 NeutralCurve(float3 x) { return (x*(.2*x+.24*.29)+.272*.02)/(x*(.2*x+.29)+.272*.3)-.02/.3; }
float3 Neutral(float3 x) { float white = 1/NeutralCurve(5.3).x; return NeutralCurve(x*white)*white; }
// Narkowicz fit of the ACES reference rendering transform.
float3 Aces(float3 x) { x *= .6; return saturate(x*(2.51*x+.03)/(x*(2.43*x+.59)+.14)); }
// Colour grading in HDR, followed by the tonemapper.
float3 GradeColor(float3 c) {
    c = mul(LMSToLin,mul(LinToLMS,c)*GradeBalance);
    c = FromLogC((ToLogC(c)-.4135884)*GradeParams.y+.4135884);
    c = max(c*GradeFilter,0);
    float l = Luma(c);
    float sh = 1-smoothstep(GradeLimits.x,GradeLimits.y,l), hi = smoothstep(GradeLimits.z,GradeLimits.w,l);
    c = c*GradeShadows*sh+c*GradeMidtones*(1-sh-hi)+c*GradeHighlights*hi;
    c = c*GradeGain+GradeLift;
    c = max(sign(c)*pow(abs(c),GradeGamma),0);
    l = Luma(c); c = l+GradeParams.z*(c-l);
    c = max(c,0);
    return GradeParams.w==3 ? AgX(c) : GradeParams.w==1 ? Neutral(c) : GradeParams.w==2 ? Aces(c) : saturate(c);
}
// Lens flares: what is very bright on screen, seen again on the other side of its middle as a row of faint ghosts, and spread
// into a ring. Source is a small level of the bloom. The threshold is held against the exposed picture, so a lamp at night counts.
float3 Glare(float2 uv) {
    float2 off = abs(uv-.5)*2;
    float3 c = Fetch(Source,uv);
    float exposure = GradeParams.x*exp2(tex2Dlod(ExposureSampler,float4(.5,.5,0,0)).r*ExposureOn);
    float bright = max(c.r,max(c.g,c.b))*exposure;
    // (held to a few times the threshold: a flash would fill the lens)
    return c*(saturate((bright-FlareParams.y)/max(bright,1e-4))*min(1,FlareParams.y*6/max(bright,1e-4))*saturate(3-3*max(off.x,off.y)));
}
float4 FlareGhosts(ScreenVertex v): SV_Target0 {
    float2 from = 1-v.UV, stride = (.5-from)*FlareParams.z;
    static const float3 Tint[4] = {{1,.72,.45},{.5,.85,1},{.75,.55,1},{.5,1,.7}};
    float3 sum = 0;
    [unroll] for (int i=0; i<4; i++) {
        float2 at = from+stride*(i*1.35+.35*(i&1)), split = stride*.05;
        // (each colour bent a little differently)
        sum += float3(Glare(at-split).r,Glare(at).g,Glare(at+split).b)*Tint[i]*(1-i*.18);
    }
    float aspect = SourceSize.z/SourceSize.w;
    float2 out = (v.UV-.5)*float2(aspect,1);
    float r = length(out);
    float2 ring = v.UV-out/max(r,1e-4)*FlareParams.w/float2(aspect,1);
    sum += float3(Glare(ring*.992+.004).r,Glare(ring).g,Glare(ring*1.008-.004).b)*.35;
    return float4(sum,1);
}
// Interleaved gradient noise: even across a neighbourhood, so it reads as grain rather than a pattern.
float Noise(float2 pixel) { return frac(52.9829189*frac(dot(pixel,float2(.06711056,.00583715)))); }
// The final composite: chromatic aberration, bloom, vignette, then grading at post exposure.
float4 Uber(ScreenVertex v): SV_Target0 {
    float2 uv = v.UV; float3 c;
    float4 scene = tex2Dlod(Source,float4(uv,0,0));
    float3 lit = lerp(SrgbToLinear(scene.rgb),scene.rgb,SceneIsLinear);
    if (ChromaAmount>0) {
        float2 coords = 2*uv-1; float2 delta = (-coords*dot(coords,coords)*ChromaAmount)/3;
        c = float3(lit.r,SceneLinear(uv+delta).g,SceneLinear(uv+2*delta).b);
    } else c = lit;
    c += (BloomComposite.w>0?Bicubic(GlowSampler,uv,LowSize):Fetch(GlowSampler,uv))*BloomComposite.rgb;
    [branch] if (PER_PIXEL(ShaftLight.w>0,uv.x)) c += Fetch(ShaftSampler,uv)*ShaftLight.rgb;
    [branch] if (PER_PIXEL(FlareParams.x>0,uv.x)) c += Fetch(FlareTexture,uv)*FlareParams.x;
    float2 d = abs(uv-VignetteParams.xy)*VignetteParams.z; d.x *= VignetteColor.w;
    c *= lerp(VignetteColor.rgb,1,pow(saturate(1-dot(d,d)),VignetteParams.w));
    float exposure = GradeParams.x*exp2(tex2Dlod(ExposureSampler,float4(.5,.5,0,0)).r*ExposureOn);
    float3 encoded = LinearToSrgb(GradeColor(c*exposure));
    encoded = lerp(encoded,LinearToSrgb(saturate(lit)),saturate(scene.a*OutsideScale));
    // Triangular noise of one display step hides the bands an 8-bit target cuts into smooth gradients.
    float2 pixel = uv*SourceSize.zw;
    encoded += (Noise(pixel)+Noise(pixel+float2(47.0,17.0))-1)*Output.x;
    return float4(encoded,lerp(1,dot(saturate(encoded),float3(.299,.587,.114)),Output.y));
}
// Edge smoothing over the display-encoded frame, whose alpha holds luma (FXAA 3.11 quality search).
// Most pixels leave after five samples; an edge pixel walks along the edge to find where it ends and
// blends toward the neighbour across it by its position on that span.
float4 Encoded(float2 uv) { return tex2Dlod(Source,float4(uv,0,0)); }
float4 SmoothEdges(ScreenVertex v): SV_Target0 {
    float2 uv = v.UV, t = SourceSize.xy;
    float4 m = Encoded(uv);
    float lN = Encoded(uv+float2(0,-t.y)).a, lS = Encoded(uv+float2(0,t.y)).a;
    float lW = Encoded(uv+float2(-t.x,0)).a, lE = Encoded(uv+float2(t.x,0)).a;
    float hi = max(max(lN,lS),max(lW,max(lE,m.a))), lo = min(min(lN,lS),min(lW,min(lE,m.a)));
    float range = hi-lo;
    if (range < max(.04,hi*.125)) return float4(m.rgb,1);
    float lNW = Encoded(uv+float2(-t.x,-t.y)).a, lNE = Encoded(uv+float2(t.x,-t.y)).a;
    float lSW = Encoded(uv+float2(-t.x,t.y)).a, lSE = Encoded(uv+float2(t.x,t.y)).a;
    float horizontal = abs(lN+lS-2*m.a)*2+abs(lNE+lSE-2*lE)+abs(lNW+lSW-2*lW);
    float vertical = abs(lW+lE-2*m.a)*2+abs(lNW+lNE-2*lN)+abs(lSW+lSE-2*lS);
    bool flat = horizontal >= vertical;               // the edge runs along x
    float l1 = flat?lN:lW, l2 = flat?lS:lE;
    bool first = abs(l1-m.a) >= abs(l2-m.a);          // the steeper side is the one before this pixel
    float gradient = .25*max(abs(l1-m.a),abs(l2-m.a));
    float across = (flat?t.y:t.x)*(first?-1:1);
    float edgeLuma = .5*((first?l1:l2)+m.a);
    float2 along = flat?float2(t.x,0):float2(0,t.y);
    float2 start = uv+(flat?float2(0,across*.5):float2(across*.5,0));
    float2 back = start-along, ahead = start+along;
    float endBack = Encoded(back).a-edgeLuma, endAhead = Encoded(ahead).a-edgeLuma;
    bool doneBack = abs(endBack) >= gradient, doneAhead = abs(endAhead) >= gradient;
    static const float Stride[5] = {1.5,2,2,4,8};
    [unroll] for (int i=0; i<5; i++) {
        if (!doneBack) { back -= along*Stride[i]; endBack = Encoded(back).a-edgeLuma; doneBack = abs(endBack) >= gradient; }
        if (!doneAhead) { ahead += along*Stride[i]; endAhead = Encoded(ahead).a-edgeLuma; doneAhead = abs(endAhead) >= gradient; }
    }
    float toBack = flat?uv.x-back.x:uv.y-back.y, toAhead = flat?ahead.x-uv.x:ahead.y-uv.y;
    bool below = m.a < edgeLuma;
    bool nearEndBelow = (toBack<toAhead?endBack:endAhead) < 0;
    float shift = nearEndBelow != below ? .5-min(toBack,toAhead)/(toBack+toAhead) : 0;
    // A lone bright or dark pixel has no span to measure; it blends by its contrast with the neighbourhood.
    float lone = saturate(abs((2*(lN+lS+lW+lE)+lNW+lNE+lSW+lSE)/12-m.a)/range);
    lone = lone*lone*(3-2*lone);
    shift = max(shift,lone*lone*.5);
    return float4(Encoded(uv+(flat?float2(0,shift*across):float2(shift*across,0))).rgb,1);
}


//! technique Prefilter
//!   pass P0 vertex=Project fragment=BloomPrefilter
 
//! technique BlurH
//!   pass P0 vertex=Project fragment=BloomBlurH
 
//! technique BlurV
//!   pass P0 vertex=Project fragment=BloomBlurV
 
//! technique Upsample
//!   pass P0 vertex=Project fragment=BloomUpsample
 
//! technique Composite
//!   pass P0 vertex=Project fragment=Uber


//! technique Smooth
//!   pass P0 vertex=Project fragment=SmoothEdges
 
//! technique Flare
//!   pass P0 vertex=Project fragment=FlareGhosts

//! technique ShaftMask
//!   pass P0 vertex=Project fragment=ShaftSky
 
//! technique ShaftBlur
//!   pass P0 vertex=Project fragment=ShaftSmear


//! technique MotionBlur
//!   pass P0 vertex=Project fragment=MotionSmear
 
//! technique FocusPrefilter
//!   pass P0 vertex=Project fragment=FocusField
 
//! technique FocusBlur
//!   pass P0 vertex=Project fragment=FocusDisc
 
//! technique FocusComposite
//!   pass P0 vertex=Project fragment=FocusBlend


//! technique Luminance
//!   pass P0 vertex=Project fragment=LogLuminance
 
//! technique Average
//!   pass P0 vertex=Project fragment=AverageDown
 
//! technique Adapt
//!   pass P0 vertex=Project fragment=AdaptExposure

