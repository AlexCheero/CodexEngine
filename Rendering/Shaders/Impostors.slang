#include "Legacy.inc.slang"
// Impostors.inc.slang under the engine's own light, for games without an effect of their own: ImpostorLit in the stock frame,
// ImpostorLitMoving where it follows moving objects, ImpostorShadow into the sun's map, ImpostorPreview for tools.
// Poses are rows of ImpostorPoses, three texels a joint. The card's look multiplies the albedo; its fade is a share of dots.
float4x4 ViewProjection;
float3 EyePosition;
//! sampler ImpostorPoses filter=Point address=Clamp
[[vk::binding(48, 0)]] Sampler2D ImpostorPoses;
float3x4 PoseRows(float row, float joint)
{
    int3 at = int3((int)(joint+.5)*3,(int)(row+.5),0);
    return float3x4(ImpostorPoses.Load(at),ImpostorPoses.Load(at+int3(1,0,0)),ImpostorPoses.Load(at+int3(2,0,0)));
}
#define IMPOSTOR_POSE(row,joint) PoseRows(row,joint)
#define IMPOSTOR_REGIONS
#include "Impostors.inc.slang"
#include "ColorSpace.inc.slang"
#include "StockLight.inc.slang"
#include "DitheredFade.inc.slang"

ImpostorCard CardVertex(float2 corner : POSITION0, ImpostorInstance i) { return PlaceImpostor(corner,i,ViewProjection); }

struct CardLit { float4 scene : SV_Target0; float4 surface : SV_Target1; float depth : SV_Depth; };
struct CardMoving { float4 scene : SV_Target0; float4 surface : SV_Target1; float number : SV_Target2; float depth : SV_Depth; };
CardLit LitCard(ImpostorCard card)
{
    clip(card.state.y-DitherThreshold(card.clip.xy));
    ImpostorHit hit = TraceImpostor(card,ViewProjection);
    float3 albedo = Linear(hit.albedo*card.look.rgb), toEye = normalize(EyePosition-hit.position);
    float sun = SunVisibility(hit.position,hit.normal);
    float3 light = StockShade(hit.position,toEye,hit.normal,hit.normal,albedo,1-hit.smoothness,hit.metalness,sun,hit.occlusion);
    CardLit o;
    // (alpha: sky 1, a surface its distance d as d / (32 + d), as Lit.frag.inc.slang)
    o.scene = float4(light+Linear(hit.emission),hit.viewDepth/(32+hit.viewDepth));
    o.surface = float4(albedo*(1-hit.metalness)*StockSky(hit.normal)*hit.occlusion,hit.viewDepth);
    o.depth = hit.depth;
    return o;
}
CardMoving MovingCard(ImpostorCard card)
{
    CardLit lit = LitCard(card);
    CardMoving o;
    o.scene = lit.scene; o.surface = lit.surface; o.number = card.state.z; o.depth = lit.depth;
    return o;
}
struct CardDepth { float4 color : SV_Target0; float depth : SV_Depth; };
CardDepth ShadowCard(ImpostorCard card)
{
    clip(card.state.y-DitherThreshold(card.clip.xy));
    CardDepth o;
    o.depth = TraceImpostor(card,ViewProjection).depth;
    o.color = o.depth;
    return o;
}
// As Preview.frag.inc.slang lights a mesh, straight to a displayed target.
CardDepth PreviewCard(ImpostorCard card)
{
    clip(card.state.y-DitherThreshold(card.clip.xy));
    ImpostorHit hit = TraceImpostor(card,ViewProjection);
    float3 toEye = normalize(EyePosition-hit.position);
    float light = .34+.22*(hit.normal.y*.5+.5)+.52*saturate(dot(hit.normal,normalize(toEye+float3(.35,.7,.1))));
    CardDepth o;
    o.color = float4(saturate(hit.albedo*card.look.rgb*light+hit.emission),1);
    o.depth = hit.depth;
    return o;
}
//! technique ImpostorLit
//!   pass P0 vertex=CardVertex fragment=LitCard
//! technique ImpostorLitMoving
//!   pass P0 vertex=CardVertex fragment=MovingCard
//! technique ImpostorShadow
//!   pass P0 vertex=CardVertex fragment=ShadowCard
//! technique ImpostorPreview
//!   pass P0 vertex=CardVertex fragment=PreviewCard
