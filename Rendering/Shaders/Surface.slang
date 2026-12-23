#include "Legacy.inc.slang"
#include "SurfaceInterface.inc.slang"
#include "Mesh.vert.inc.slang"
#include "Yard.frag.inc.slang"
#include "Lit.frag.inc.slang"
#include "Inspection.frag.inc.slang"



//! technique StaticYard
//!   pass P0 vertex=StaticVertex fragment=YardFragment


// The stock frame's (Rendering/Frame): opaque and cut-out surfaces, then what is seen through, premultiplied.
//! technique StaticLit
//!   pass P0 vertex=StaticVertex fragment=LitFragment

// The same where the frame follows moving objects.
#include "MovingSurface.inc.slang"
float ObjectNumber;
MovingSurface LitMovingFragment(SurfaceVertex v) { return WithNumber(LitFragment(v),ObjectNumber); }
//! technique StaticLitMoving
//!   pass P0 vertex=StaticVertex fragment=LitMovingFragment

//! technique StaticGlass
//!   pass P0 vertex=StaticVertex fragment=LitGlass


//! technique StaticFrame
//!   pass P0 vertex=StaticVertex fragment=FrameFragment

ShadowVertex StaticCaster(MeshVertex v) { return ProjectCaster(StaticVertex(v)); }

//! technique StaticShadow
//!   pass P0 vertex=StaticCaster fragment=ShadowDepth


