#ifndef CODEX_SKINNED_MOTION
#define CODEX_SKINNED_MOTION
// Which moving piece a skinned vertex belongs to, for the target of object numbers (CodexEngine.Rendering.ObjectMotion).
// SkinnedMeshRenderer fills BoneNumbers in the order of the part's palette (SkinnedMeshRenderer.Follow). A vertex goes with the bone that
// has the most of it: no second set of matrices and no second position, at the price of skin between two bones going with
// one of them. Pass the number on `nointerpolation` and return it in SV_Target2.
float4 BoneNumbers[16];

float BoneNumber(float4 indices, float4 weights)
{
    float most = weights.x, bone = indices.x;
    if (weights.y > most) { most = weights.y; bone = indices.y; }
    if (weights.z > most) { most = weights.z; bone = indices.z; }
    if (weights.w > most) bone = indices.w;
    int at = (int)(bone+.5);
    return BoneNumbers[at >> 2][at & 3];
}
#endif
