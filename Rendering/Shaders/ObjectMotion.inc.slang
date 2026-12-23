// Where a surface that moves on its own was a frame ago (CodexEngine.Rendering.ObjectMotion). The opaque pass writes
// beside the scene the number of the moving object each pixel shows (0: nothing moved but the camera); a pass that
// follows surfaces back in time includes this file, reads that number, and asks MovedFrom for the numbers above 0.
[[vk::binding(14, 0)]] StructuredBuffer<float4> ObjectMotions;   // three per object: what gives clip x, y and w
float ObjectMotionCount;                                         // objects in the table; 0: no object is followed

// `place` is (ndc·depth, depth, 1), as the camera's Reproject takes it; returns the last frame's clip x, y, z (0) and w.
float4 MovedFrom(float4 place, float number)
{
    uint at = (uint)(number+.5)*3;
    return float4(dot(place,ObjectMotions[at]),dot(place,ObjectMotions[at+1]),0,dot(place,ObjectMotions[at+2]));
}
bool Moves(float number) { return number>.5 && number<ObjectMotionCount+.5; }
