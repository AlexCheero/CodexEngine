#include "ColorSpace.inc.slang"
SurfaceVertex ProjectMesh(MeshVertex input)
{
    SurfaceVertex output;
    float4 world = float4(FromOrigin(input.position.xyz, World), 1);
    output.clip = mul(world, ViewProjection);
    output.positionWS = world.xyz;
    output.normalWS = normalize(mul(input.normal, (float3x3)World));
    output.tangentWS = float4(normalize(mul(input.tangent.xyz,(float3x3)World)),input.tangent.w);
    output.uv = input.uv;
    output.color = input.color;
    // The baked light is stored sRGB-encoded so its dark end keeps its precision.
    output.indirect = Linear(input.indirect.rgb);
    return output;
}
SurfaceVertex StaticVertex(MeshVertex input) { return ProjectMesh(input); }

