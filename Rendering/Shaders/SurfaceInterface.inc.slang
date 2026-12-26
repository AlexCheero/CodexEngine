struct MeshVertex
{
    float4 position : POSITION0;
    float3 normal : NORMAL0;
    float4 tangent : TANGENT0;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
    float4 indirect : COLOR1;
};
struct SurfaceVertex
{
    float4 clip : SV_Position;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    float4 tangentWS : TEXCOORD2;
    float2 uv : TEXCOORD3;
    float3 indirect : TEXCOORD4;
    float4 color : COLOR0;
};
float4x4 World;
float4x4 ViewProjection;
float3 EyePosition;
// Where the picture's zero lies in the world (0: at the world's own). Far from the world's zero its floats are millimetres
// apart, and the sums of big numbers in a matrix are worse, so a game with a large world draws round a point near the eye: World and
// the vertices stay in the world, the vertex stages take RenderOrigin off, and everything after them (positionWS, ViewProjection,
// EyePosition, the lights) counts from there. Whole numbers of metres, and one frame's passes all the same.
float3 RenderOrigin;
// A place of a mesh through its matrix, from RenderOrigin: the two big numbers meet first, and exactly.
float3 FromOrigin(float3 local, float4x4 world)
{
    precise float3 shift = world[3].xyz - RenderOrigin;
    return mul(local, (float3x3)world) + shift;
}

