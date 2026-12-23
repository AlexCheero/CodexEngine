// What an opaque stock fragment returns when the frame follows moving objects: LitSurface and, beside it, the number of the
// moving object the pixel shows (ScreenSpaceAmbientOcclusion.ObjectIds).
struct MovingSurface { float4 scene : SV_Target0; float4 ambientDepth : SV_Target1; float number : SV_Target2; };
MovingSurface WithNumber(LitSurface s, float number)
{
    MovingSurface o;
    o.scene = s.scene; o.ambientDepth = s.ambientDepth; o.number = number;
    return o;
}
