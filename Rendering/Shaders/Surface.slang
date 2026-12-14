#include "Legacy.inc.slang"
#include "SurfaceInterface.inc.slang"
#include "Mesh.vert.inc.slang"
#include "Yard.frag.inc.slang"
#include "Inspection.frag.inc.slang"



//! technique StaticYard
//!   pass P0 vertex=StaticVertex fragment=YardFragment


//! technique StaticFrame
//!   pass P0 vertex=StaticVertex fragment=FrameFragment

ShadowVertex StaticCaster(MeshVertex v) { return ProjectCaster(StaticVertex(v)); }

//! technique StaticShadow
//!   pass P0 vertex=StaticCaster fragment=ShadowDepth


