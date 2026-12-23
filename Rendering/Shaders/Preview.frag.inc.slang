// The base texture under a light at the eye's shoulder and a little from above, both sides, straight to a display-encoded target:
// a tool's look at a model, needing no sun, shadows or sky.
float4 PreviewFragment(SurfaceVertex v) : SV_Target0
{
    float4 surface = tex2D(BaseMap, v.uv) * v.color;
    clip(surface.a - AlphaCutoff);
    float3 eye = normalize(EyePosition - v.positionWS);
    float3 n = normalize(v.normalWS);
    if (dot(n, eye) < 0) n = -n;
    float light = 0.34 + 0.22 * (n.y * 0.5 + 0.5) + 0.52 * saturate(dot(n, normalize(eye + float3(0.35, 0.7, 0.1))));
    return float4(saturate(surface.rgb * light), 1);
}
