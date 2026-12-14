// Rigid and skinned vertex stages share the colour pass's deformation, UV and alpha cutoff.
struct ShadowVertex {
    float4 clip : SV_Position;
    float4 surface : TEXCOORD0;
};
ShadowVertex ProjectCaster(SurfaceVertex v) {
    ShadowVertex o;
    o.clip = v.clip;
    o.surface = float4(v.uv, v.color.a, v.clip.z);
    return o;
}
float4 ShadowDepth(ShadowVertex v) : SV_Target0 {
    clip(tex2D(AlbedoSampler,v.surface.xy).a*v.surface.z-AlphaCutoff);
    return v.surface.w;
}
