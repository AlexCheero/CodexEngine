// Depth pyramid (DepthPyramid, Hi-Z) for GPU occlusion culling: each level keeps per texel the farthest depth of the 2x2
// texels under it. FromDepth builds the first level (half the source's size) from a texture holding the eye depth along
// the view axis in alpha (ScreenSpaceAmbientOcclusion.Surfaces); FromLevel builds each next level from the one before.
// Every level lives in one float buffer, row-major, one after another. A level's texel (x, y) covers the source pixels
// [x, x + 1) * 2^(level + 1) on each axis; where an odd size leaves a child out of range, the edge child stands in (it is
// one of the pixels covered, so the farthest stays exact).
//! technique FromDepth
//!   pass P0 compute=FromDepth
//! technique FromLevel
//!   pass P0 compute=FromLevel

//! sampler PyramidSource filter=Point address=Clamp
[[vk::binding(16, 0)]] Sampler2D PyramidSource;
[[vk::binding(12, 0)]] RWStructuredBuffer<float> Pyramid;

float4 PyramidStep;   // source width, source height, the source level's first float, this level's first float
float4 PyramidSize;   // this level's width, height

[shader("compute")]
[numthreads(8, 8, 1)]
void FromDepth(uint3 id : SV_DispatchThreadID)
{
    uint2 size = (uint2)PyramidSize.xy;
    if (id.x >= size.x || id.y >= size.y) return;
    int2 last = int2(PyramidStep.xy) - 1;
    int2 p = int2(id.xy) * 2;
    float a = PyramidSource.Load(int3(min(p, last), 0)).a;
    float b = PyramidSource.Load(int3(min(p + int2(1, 0), last), 0)).a;
    float c = PyramidSource.Load(int3(min(p + int2(0, 1), last), 0)).a;
    float d = PyramidSource.Load(int3(min(p + int2(1, 1), last), 0)).a;
    Pyramid[(uint)PyramidStep.w + id.y * size.x + id.x] = max(max(a, b), max(c, d));
}

[shader("compute")]
[numthreads(8, 8, 1)]
void FromLevel(uint3 id : SV_DispatchThreadID)
{
    uint2 size = (uint2)PyramidSize.xy;
    if (id.x >= size.x || id.y >= size.y) return;
    uint2 last = (uint2)PyramidStep.xy - 1;
    uint width = (uint)PyramidStep.x, from = (uint)PyramidStep.z;
    uint2 p = id.xy * 2;
    uint2 q = min(p + 1, last);
    float a = Pyramid[from + p.y * width + p.x];
    float b = Pyramid[from + p.y * width + q.x];
    float c = Pyramid[from + q.y * width + p.x];
    float d = Pyramid[from + q.y * width + q.x];
    Pyramid[(uint)PyramidStep.w + id.y * size.x + id.x] = max(max(a, b), max(c, d));
}
