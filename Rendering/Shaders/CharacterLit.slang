#include "Legacy.inc.slang"
// Skinned meshes under the stock frame's light (Lit.frag.inc.slang), for a SkinnedMeshRenderer in a pass of the game's:
// AnimatedLit, AnimatedLitMoving where the frame follows moving objects, AnimatedGlass for DrawBlended, AnimatedShadow.
struct SkinInput
{
    float4 position : POSITION0;
    float3 normal : NORMAL0;
    float2 uv : TEXCOORD0;
    float4 indices : BLENDINDICES0;
    float4 weights : BLENDWEIGHT0;
};
#include "SurfaceInterface.inc.slang"
#include "Character.vert.inc.slang"
#include "Yard.frag.inc.slang"
// (the vertex stage's Tint colours the part; the stock light's own stays white)
#define Tint LitTint
#include "Lit.frag.inc.slang"
#undef Tint
#include "Inspection.frag.inc.slang"
#include "MovingSurface.inc.slang"
#include "SkinnedMotion.inc.slang"

struct MovingVertex { SurfaceVertex surface; nointerpolation float number : TEXCOORD5; };
MovingVertex MovingCharacter(SkinInput v)
{
    MovingVertex o;
    o.surface = CharacterVertex(v);
    o.number = BoneNumber(v.indices,v.weights);
    return o;
}
MovingSurface MovingFragment(MovingVertex v) { return WithNumber(LitFragment(v.surface),v.number); }
ShadowVertex AnimatedCaster(SkinInput v) { return ProjectCaster(CharacterVertex(v)); }

//! technique AnimatedLit
//!   pass P0 vertex=CharacterVertex fragment=LitFragment
//! technique AnimatedLitMoving
//!   pass P0 vertex=MovingCharacter fragment=MovingFragment
//! technique AnimatedGlass
//!   pass P0 vertex=CharacterVertex fragment=LitGlass
//! technique AnimatedFrame
//!   pass P0 vertex=CharacterVertex fragment=FrameFragment
//! technique AnimatedShadow
//!   pass P0 vertex=AnimatedCaster fragment=ShadowDepth
