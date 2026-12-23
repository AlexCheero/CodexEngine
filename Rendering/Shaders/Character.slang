#include "Legacy.inc.slang"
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
#include "Inspection.frag.inc.slang"
#include "Preview.frag.inc.slang"
//! technique AnimatedCharacter
//!   pass P0 vertex=CharacterVertex fragment=YardFragment
//! technique AnimatedFrame
//!   pass P0 vertex=CharacterVertex fragment=FrameFragment
//! technique AnimatedPreview
//!   pass P0 vertex=CharacterVertex fragment=PreviewFragment
ShadowVertex AnimatedCaster(SkinInput v) { return ProjectCaster(CharacterVertex(v)); }
//! technique AnimatedShadow
//!   pass P0 vertex=AnimatedCaster fragment=ShadowDepth
